using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Audio
{

    /// <summary>
    /// Production-ready 2D & 3D AudioService featuring:
    /// - AudioSource pooling + AudioMixerGroup routing + Master & per-channel volume/mute persistence
    /// - True BGM Cross-fade (PlayMusic / PlayMusicClip / PlayMusicAsync)
    /// - Anti-spam Cooldown + MaxPolyphony + Random Clip Variations + Pitch randomization
    /// - Full 3D spatial sound (WorldPosition, FollowTarget via LateTick, Min/MaxDistance, Rolloff, Doppler)
    /// - Pool-safe AudioPlaybackHandle for controlling/stopping looping voices
    /// - Automatic pause/resume on AppBootstrapper backgrounding
    /// </summary>
    public sealed partial class AudioService : IAudioService, IAudioVoiceController, IAsyncInitializable, ILateTickable, IUnscaledTickable
    {
        private const string SettingsKey = "audio_settings";
        private static readonly AudioChannel[] s_AllChannels = (AudioChannel[])Enum.GetValues(typeof(AudioChannel));

        private sealed class ActiveVoice
        {
            public int VoiceId;
            public string ClipId;
            public AudioSource Source;
            public AudioChannel Channel;
            public float BaseVolume;
            public Transform FollowTarget;
            public bool HasFollowTarget;
            public bool AutoRecycle;
            public float ExpireAtUnscaledTime;
            public AssetHandle<AudioClip> ClipHandle;
            public CancellationTokenSource FadeCts;
        }

        private readonly IAssetProvider _assets;
        private readonly IStorageService _storage;
        private readonly AudioLibrarySO _library;
        private readonly AppBootstrapper _bootstrapper;
        private readonly ILogService _log;
        private readonly int _poolSize;

        private readonly Dictionary<AudioChannel, float> _volumes = new(6);
        private readonly Dictionary<AudioChannel, bool> _muted = new(6);
        private readonly Dictionary<string, float> _lastPlayedTime = new(32);
        private readonly Dictionary<int, string> _directClipIdCache = new(16);
        private readonly Stack<AudioSource> _sourcePool = new(16);
        private readonly Stack<ActiveVoice> _voicePool = new(24);
        private readonly List<ActiveVoice> _activeVoices = new(24);

        private float _masterVolume = 1f;
        private bool _masterMuted;
        private int _nextVoiceId = 1;
        private ActiveVoice _currentMusic;
        private GameObject _audioRoot;

        public AudioService(
            IAssetProvider assets,
            IStorageService storage = null,
            AudioLibrarySO library = null,
            AppBootstrapper bootstrapper = null,
            ILogService log = null,
            int initialSourcePoolSize = 16)
        {
            _assets = assets ?? throw new ArgumentNullException(nameof(assets));
            _storage = storage;
            _library = library;
            _bootstrapper = bootstrapper;
            _log = log;
            _poolSize = Mathf.Max(4, initialSourcePoolSize);

            for (int i = 0; i < s_AllChannels.Length; i++)
            {
                var ch = s_AllChannels[i];
                _volumes[ch] = 1f;
                _muted[ch] = false;
            }
        }

        public async UniTask InitializeAsync(CancellationToken ct)
        {
            _audioRoot = new GameObject("[GameCore.AudioRoot]");
            UnityEngine.Object.DontDestroyOnLoad(_audioRoot);

            for (int i = 0; i < _poolSize; i++)
                _sourcePool.Push(CreateSource(i));

            if (_storage != null)
            {
                var saved = await _storage.LoadAsync<AudioSettingsData>(SettingsKey, null, StorageOptions.Prefs(), ct);
                if (saved != null)
                {
                    _masterVolume = Mathf.Clamp01(saved.MasterVolume);
                    _masterMuted = saved.MasterMuted;
                    if (saved.Volumes != null)
                    {
                        foreach (var kv in saved.Volumes) _volumes[kv.Key] = Mathf.Clamp01(kv.Value);
                    }
                    if (saved.Muted != null)
                    {
                        foreach (var kv in saved.Muted) _muted[kv.Key] = kv.Value;
                    }
                }
            }

            if (_bootstrapper != null)
                _bootstrapper.OnPauseChanged += HandleAppPause;
        }

        // ===========================
        // FIRE-AND-FORGET SHORTHANDS
        // ===========================
        public void Play(string clipKey, AudioPlayOptions? options = null)
        {
            // Fast 0-GC synchronous path when clip is already in AudioLibrarySO!
            if (TryPlayLibrarySync(clipKey, options, out _)) return;
            PlayAsync(clipKey, options).Forget();
        }

        public void PlayAtPosition(string clipKey, Vector3 position, AudioPlayOptions? options = null)
        {
            var opt = options ?? AudioPlayOptions.Default3D;
            opt.WorldPosition = position;
            opt.FollowTarget = null;
            if (opt.SpatialBlend <= 0f) opt.SpatialBlend = 1f;
            if (TryPlayLibrarySync(clipKey, opt, out _)) return;
            PlayAsync(clipKey, opt).Forget();
        }

        public void PlayAttached(string clipKey, Transform target, AudioPlayOptions? options = null)
        {
            if (target == null) return;
            var opt = options ?? AudioPlayOptions.Default3D;
            opt.FollowTarget = target;
            opt.WorldPosition = target.position;
            if (opt.SpatialBlend <= 0f) opt.SpatialBlend = 1f;
            if (TryPlayLibrarySync(clipKey, opt, out _)) return;
            PlayAsync(clipKey, opt).Forget();
        }

        private bool TryPlayLibrarySync(string clipKey, AudioPlayOptions? explicitOptions, out ActiveVoice voice)
        {
            voice = null;
            if (string.IsNullOrEmpty(clipKey) || _library == null) return false;
            if (!_library.TryGetEntry(clipKey, out var entry) || entry == null) return false;

            AudioClip clip = entry.PickDirectOrVariationClip();
            if (clip == null) return false;

            var opt = BuildEffectiveOptions(entry, explicitOptions);
            if (!PassRateAndPolyphonyLimits(clipKey, opt))
                return true; // Rate-limited cleanly without falling back to async

            voice = SpawnAndPlayVoice(clipKey, clip, default, opt);
            return true;
        }

        public void PlayMusic(string clipKey, float crossFadeSeconds = 0.6f, float volume = 1f)
        {
            PlayMusicAsync(clipKey, crossFadeSeconds, volume).Forget();
        }

        // ===========================
        // DIRECT AUDIOCLIP PLAYBACK
        // ===========================
        public AudioPlaybackHandle PlayClip(AudioClip clip, AudioPlayOptions? options = null)
        {
            if (clip == null) return AudioPlaybackHandle.None;
            var opt = options ?? AudioPlayOptions.DefaultSfx;
            var voice = PlayDirectClipInternal(clip, opt);
            return voice != null ? new AudioPlaybackHandle(this, voice.VoiceId) : AudioPlaybackHandle.None;
        }

        public AudioPlaybackHandle PlayClipAtPosition(AudioClip clip, Vector3 position, AudioPlayOptions? options = null)
        {
            if (clip == null) return AudioPlaybackHandle.None;
            var opt = options ?? AudioPlayOptions.Default3D;
            opt.WorldPosition = position;
            opt.FollowTarget = null;
            if (opt.SpatialBlend <= 0f) opt.SpatialBlend = 1f;
            var voice = PlayDirectClipInternal(clip, opt);
            return voice != null ? new AudioPlaybackHandle(this, voice.VoiceId) : AudioPlaybackHandle.None;
        }

        public AudioPlaybackHandle PlayClipAttached(AudioClip clip, Transform target, AudioPlayOptions? options = null)
        {
            if (clip == null || target == null) return AudioPlaybackHandle.None;
            var opt = options ?? AudioPlayOptions.Default3D;
            opt.FollowTarget = target;
            opt.WorldPosition = target.position;
            if (opt.SpatialBlend <= 0f) opt.SpatialBlend = 1f;
            var voice = PlayDirectClipInternal(clip, opt);
            return voice != null ? new AudioPlaybackHandle(this, voice.VoiceId) : AudioPlaybackHandle.None;
        }

        public void PlayMusicClip(AudioClip clip, float crossFadeSeconds = 0.6f, float volume = 1f)
        {
            if (clip == null) return;
            string clipId = GetDirectClipId(clip);
            if (_currentMusic != null && _currentMusic.ClipId == clipId && _currentMusic.Source != null && _currentMusic.Source.isPlaying)
                return;

            var oldMusic = _currentMusic;
            _currentMusic = null;
            if (oldMusic != null)
                FadeOutAndReleaseAsync(oldMusic, crossFadeSeconds, CancellationToken.None).Forget();

            var musicOptions = AudioPlayOptions.DefaultMusic;
            musicOptions.Volume = volume;
            musicOptions.FadeInSeconds = crossFadeSeconds;

            _currentMusic = SpawnAndPlayVoice(clipId, clip, default, musicOptions);
        }

        // ===========================
        // ASYNC PLAYBACK
        // ===========================
        public UniTask PlayAsync(string clipKey, AudioPlayOptions? options = null, CancellationToken ct = default)
        {
            return PlayInternalAsync(clipKey, options, ct).AsUniTask();
        }

        public UniTask PlayAtPositionAsync(string clipKey, Vector3 position, AudioPlayOptions? options = null, CancellationToken ct = default)
        {
            var opt = options ?? AudioPlayOptions.Default3D;
            opt.WorldPosition = position;
            opt.FollowTarget = null;
            if (opt.SpatialBlend <= 0f) opt.SpatialBlend = 1f;
            return PlayAsync(clipKey, opt, ct);
        }

        public async UniTask<AudioPlaybackHandle> PlayAttachedAsync(string clipKey, Transform target, AudioPlayOptions? options = null, CancellationToken ct = default)
        {
            if (target == null) return AudioPlaybackHandle.None;
            var opt = options ?? AudioPlayOptions.Default3D;
            opt.FollowTarget = target;
            opt.WorldPosition = target.position;
            if (opt.SpatialBlend <= 0f) opt.SpatialBlend = 1f;

            var voice = await PlayInternalAsync(clipKey, opt, ct);
            return voice != null ? new AudioPlaybackHandle(this, voice.VoiceId) : AudioPlaybackHandle.None;
        }

        public async UniTask PlayMusicAsync(string clipKey, float crossFadeSeconds = 0.6f, float volume = 1f, CancellationToken ct = default)
        {
            if (_currentMusic != null && _currentMusic.ClipId == clipKey && _currentMusic.Source != null && _currentMusic.Source.isPlaying)
                return;

            var oldMusic = _currentMusic;
            _currentMusic = null;

            if (oldMusic != null)
                FadeOutAndReleaseAsync(oldMusic, crossFadeSeconds, ct).Forget();

            var musicOptions = AudioPlayOptions.DefaultMusic;
            musicOptions.Volume = volume;
            musicOptions.FadeInSeconds = crossFadeSeconds;

            var voice = await PlayInternalAsync(clipKey, musicOptions, ct);
            _currentMusic = voice;
        }

        public async UniTask StopChannelAsync(AudioChannel channel, float fadeOutSeconds = 0f, CancellationToken ct = default)
        {
            var targets = new List<ActiveVoice>();
            for (int i = 0; i < _activeVoices.Count; i++)
            {
                if (_activeVoices[i].Channel == channel)
                    targets.Add(_activeVoices[i]);
            }

            if (fadeOutSeconds > 0f)
            {
                var tasks = new List<UniTask>(targets.Count);
                for (int i = 0; i < targets.Count; i++)
                {
                    var v = targets[i];
                    v.FadeCts?.Cancel();
                    tasks.Add(FadeVolumeAsync(v, v.Source.volume, 0f, fadeOutSeconds, ct));
                }
                await UniTask.WhenAll(tasks);
            }

            for (int i = 0; i < targets.Count; i++)
                ReleaseVoice(targets[i]);
        }

        // ===========================
        // VOICE HANDLE CONTROL & 3D FOLLOW TRACKING
        // ===========================
        /// <summary>Debug list of the voices currently playing, for editor tooling. Reuses <paramref name="results"/>.</summary>
        public void GetActiveVoices(List<AudioVoiceDebugInfo> results)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            results.Clear();
            for (int i = 0; i < _activeVoices.Count; i++)
            {
                var v = _activeVoices[i];
                if (v == null || v.Source == null) continue;
                results.Add(new AudioVoiceDebugInfo(v.VoiceId, v.ClipId, v.Channel, v.Source, ReferenceEquals(v, _currentMusic)));
            }
        }

        public bool IsVoiceActive(int voiceId)
        {
            var v = FindVoice(voiceId);
            return v != null && v.Source != null && v.Source.isPlaying;
        }

        public void StopVoice(int voiceId, float fadeOutSeconds = 0f)
        {
            var v = FindVoice(voiceId);
            if (v == null) return;

            if (fadeOutSeconds > 0f && v.Source != null)
                FadeOutAndReleaseAsync(v, fadeOutSeconds, CancellationToken.None).Forget();
            else
                ReleaseVoice(v);
        }

        public void SetVoiceVolume(int voiceId, float volume)
        {
            var v = FindVoice(voiceId);
            if (v == null || v.Source == null) return;
            v.BaseVolume = Mathf.Clamp01(volume);
            v.Source.volume = ComputeEffectiveVolume(v.Channel, v.BaseVolume);
        }

        public void SetVoicePitch(int voiceId, float pitch)
        {
            var v = FindVoice(voiceId);
            if (v == null || v.Source == null) return;
            v.Source.pitch = Mathf.Clamp(pitch, -3f, 3f);
        }

        public void UnscaledTick(float unscaledDeltaTime)
        {
            if (_activeVoices.Count == 0) return;
            float now = Time.unscaledTime;
            for (int i = _activeVoices.Count - 1; i >= 0; i--)
            {
                var v = _activeVoices[i];
                if (v.AutoRecycle && now >= v.ExpireAtUnscaledTime)
                {
                    ReleaseVoice(v);
                }
            }
        }

        public void LateTick(float deltaTime)
        {
            for (int i = _activeVoices.Count - 1; i >= 0; i--)
            {
                var v = _activeVoices[i];
                if (!v.HasFollowTarget) continue;

                if (v.FollowTarget == null)
                {
                    ReleaseVoice(v);
                    continue;
                }

                if (v.Source != null)
                    v.Source.transform.position = v.FollowTarget.position;
            }
        }

        public void Dispose()
        {
            if (_bootstrapper != null)
                _bootstrapper.OnPauseChanged -= HandleAppPause;

            for (int i = _activeVoices.Count - 1; i >= 0; i--)
                ReleaseVoice(_activeVoices[i]);
            _activeVoices.Clear();
            _sourcePool.Clear();
            _lastPlayedTime.Clear();
            _currentMusic = null;

            if (_audioRoot != null)
            {
                UnityEngine.Object.Destroy(_audioRoot);
                _audioRoot = null;
            }
        }
    }
}
