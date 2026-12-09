using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Audio
{
    [Serializable]
    public sealed class AudioSettingsData
    {
        public float MasterVolume = 1f;
        public bool MasterMuted = false;
        public Dictionary<AudioChannel, float> Volumes = new();
        public Dictionary<AudioChannel, bool> Muted = new();
    }

    /// <summary>
    /// Production-ready 2D & 3D AudioService featuring:
    /// - AudioSource pooling + AudioMixerGroup routing + Master & per-channel volume/mute persistence
    /// - True BGM Cross-fade (PlayMusic / PlayMusicClip / PlayMusicAsync)
    /// - Anti-spam Cooldown + MaxPolyphony + Random Clip Variations + Pitch randomization
    /// - Full 3D spatial sound (WorldPosition, FollowTarget via LateTick, Min/MaxDistance, Rolloff, Doppler)
    /// - Pool-safe AudioPlaybackHandle for controlling/stopping looping voices
    /// - Automatic pause/resume on AppBootstrapper backgrounding
    /// </summary>
    public sealed class AudioService : IAudioService, IAudioVoiceController, IAsyncInitializable, ILateTickable, IUnscaledTickable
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
        // PAUSE, MASTER & CHANNEL MIXING
        // ===========================
        public void PauseChannel(AudioChannel channel, bool paused)
        {
            for (int i = 0; i < _activeVoices.Count; i++)
            {
                var v = _activeVoices[i];
                if (v.Channel != channel || v.Source == null) continue;
                if (paused) v.Source.Pause();
                else v.Source.UnPause();
            }
        }

        public void PauseAll(bool paused)
        {
            for (int i = 0; i < _activeVoices.Count; i++)
            {
                var src = _activeVoices[i].Source;
                if (src == null) continue;
                if (paused) src.Pause();
                else src.UnPause();
            }
        }

        public void SetMasterVolume(float volume)
        {
            _masterVolume = Mathf.Clamp01(volume);
            ApplyAllChannelVolumes();
            SaveSettingsFireAndForget();
        }

        public float GetMasterVolume() => _masterVolume;

        public void SetMasterMuted(bool muted)
        {
            _masterMuted = muted;
            ApplyAllChannelVolumes();
            SaveSettingsFireAndForget();
        }

        public bool IsMasterMuted() => _masterMuted;

        public void SetChannelVolume(AudioChannel channel, float volume)
        {
            _volumes[channel] = Mathf.Clamp01(volume);
            ApplyChannelVolumes(channel);
            SaveSettingsFireAndForget();
        }

        public float GetChannelVolume(AudioChannel channel) => _volumes.TryGetValue(channel, out var v) ? v : 1f;

        public void SetChannelMuted(AudioChannel channel, bool muted)
        {
            _muted[channel] = muted;
            ApplyChannelVolumes(channel);
            SaveSettingsFireAndForget();
        }

        public bool IsChannelMuted(AudioChannel channel) => _muted.TryGetValue(channel, out var m) && m;

        // ===========================
        // VOICE HANDLE CONTROL & 3D FOLLOW TRACKING
        // ===========================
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

        // ===========================
        // INTERNAL PIPELINE
        // ===========================
        private async UniTask<ActiveVoice> PlayInternalAsync(string clipKey, AudioPlayOptions? explicitOptions, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(clipKey)) return null;

            AudioClipEntry entry = null;
            _library?.TryGetEntry(clipKey, out entry);

            var opt = BuildEffectiveOptions(entry, explicitOptions);
            bool hadFollowTarget = opt.FollowTarget != null;

            if (!PassRateAndPolyphonyLimits(clipKey, opt))
                return null;

            AudioClip clip = entry?.PickDirectOrVariationClip();
            AssetHandle<AudioClip> clipHandle = default;
            if (clip == null)
            {
                string keyToLoad = !string.IsNullOrEmpty(entry?.AddressablesKey) ? entry.AddressablesKey : clipKey;
                clipHandle = await _assets.LoadAsync<AudioClip>(keyToLoad, ct);
                clip = clipHandle.Asset;
            }

            if (clip == null)
            {
                _log?.Warn($"AudioClip '{clipKey}' could not be loaded.", "Audio");
                return null;
            }

            // If follow target was destroyed while clip was loading asynchronously, abort cleanly
            if (hadFollowTarget && opt.FollowTarget == null)
            {
                clipHandle.Dispose();
                return null;
            }

            return SpawnAndPlayVoice(clipKey, clip, clipHandle, opt);
        }

        private ActiveVoice PlayDirectClipInternal(AudioClip clip, AudioPlayOptions opt)
        {
            string clipId = GetDirectClipId(clip);
            if (!PassRateAndPolyphonyLimits(clipId, opt))
                return null;

            return SpawnAndPlayVoice(clipId, clip, default, opt);
        }

        private string GetDirectClipId(AudioClip clip)
        {
            int id = clip.GetInstanceID();
            if (!_directClipIdCache.TryGetValue(id, out string cached))
            {
                cached = $"__clip_{id}";
                _directClipIdCache[id] = cached;
            }
            return cached;
        }

        private bool PassRateAndPolyphonyLimits(string clipId, AudioPlayOptions opt)
        {
            if (opt.CooldownSeconds > 0f && _lastPlayedTime.TryGetValue(clipId, out float lastTime))
            {
                if (Time.unscaledTime - lastTime < opt.CooldownSeconds)
                    return false;
            }

            if (opt.MaxPolyphony > 0 && CountActiveVoices(clipId) >= opt.MaxPolyphony)
                return false;

            _lastPlayedTime[clipId] = Time.unscaledTime;
            return true;
        }

        private ActiveVoice SpawnAndPlayVoice(string clipId, AudioClip clip, AssetHandle<AudioClip> clipHandle, AudioPlayOptions opt)
        {
            var source = RentSource();
            source.outputAudioMixerGroup = _library?.GetMixerGroup(opt.Channel);
            source.clip = clip;
            source.loop = opt.Loop;

            float basePitch = opt.Pitch <= 0f ? 1f : opt.Pitch;
            source.pitch = opt.PitchVariance > 0f
                ? basePitch + UnityEngine.Random.Range(-opt.PitchVariance, opt.PitchVariance)
                : basePitch;

            bool hasFollowTarget = opt.FollowTarget != null;
            bool is3D = hasFollowTarget || opt.WorldPosition.HasValue || opt.SpatialBlend > 0f;
            if (is3D)
            {
                source.transform.position = hasFollowTarget
                    ? opt.FollowTarget.position
                    : (opt.WorldPosition ?? Vector3.zero);
                source.spatialBlend = opt.SpatialBlend > 0f ? Mathf.Clamp01(opt.SpatialBlend) : 1f;
                source.minDistance = opt.MinDistance > 0f ? opt.MinDistance : 1f;
                source.maxDistance = opt.MaxDistance > source.minDistance ? opt.MaxDistance : Mathf.Max(50f, source.minDistance + 1f);
                source.rolloffMode = opt.RolloffMode;
                source.dopplerLevel = Mathf.Clamp(opt.DopplerLevel, 0f, 5f);
            }
            else
            {
                source.transform.localPosition = Vector3.zero;
                source.spatialBlend = 0f;
                source.dopplerLevel = 0f;
            }

            float targetVol = ComputeEffectiveVolume(opt.Channel, opt.Volume);
            source.volume = opt.FadeInSeconds > 0f ? 0f : targetVol;
            source.Play();

            var voice = _voicePool.Count > 0 ? _voicePool.Pop() : new ActiveVoice();
            voice.VoiceId = _nextVoiceId++;
            voice.ClipId = clipId;
            voice.Source = source;
            voice.Channel = opt.Channel;
            voice.BaseVolume = opt.Volume;
            voice.FollowTarget = opt.FollowTarget;
            voice.HasFollowTarget = hasFollowTarget;
            voice.ClipHandle = clipHandle;
            voice.FadeCts = null;
            voice.AutoRecycle = !opt.Loop;
            voice.ExpireAtUnscaledTime = !opt.Loop
                ? Time.unscaledTime + (clip.length / Mathf.Max(0.05f, Mathf.Abs(source.pitch))) + 0.05f
                : 0f;
            _activeVoices.Add(voice);

            if (opt.FadeInSeconds > 0f)
            {
                voice.FadeCts = new CancellationTokenSource();
                FadeVolumeAsync(voice, 0f, targetVol, opt.FadeInSeconds, voice.FadeCts.Token).Forget();
            }

            return voice;
        }

        private static AudioPlayOptions BuildEffectiveOptions(AudioClipEntry entry, AudioPlayOptions? explicitOptions)
        {
            if (explicitOptions.HasValue)
                return explicitOptions.Value;

            if (entry != null)
            {
                return new AudioPlayOptions
                {
                    Channel = entry.Channel,
                    Volume = entry.DefaultVolume,
                    Pitch = entry.Pitch,
                    PitchVariance = entry.PitchVariance,
                    CooldownSeconds = entry.CooldownSeconds,
                    MaxPolyphony = entry.MaxPolyphony,
                    Loop = entry.Loop,
                    SpatialBlend = entry.SpatialBlend,
                    MinDistance = entry.MinDistance > 0f ? entry.MinDistance : 1f,
                    MaxDistance = entry.MaxDistance > 0f ? entry.MaxDistance : 50f,
                    RolloffMode = entry.RolloffMode,
                    DopplerLevel = entry.DopplerLevel
                };
            }

            return AudioPlayOptions.DefaultSfx;
        }

        private ActiveVoice FindVoice(int voiceId)
        {
            if (voiceId <= 0) return null;
            for (int i = 0; i < _activeVoices.Count; i++)
            {
                if (_activeVoices[i].VoiceId == voiceId)
                    return _activeVoices[i];
            }
            return null;
        }

        private int CountActiveVoices(string clipId)
        {
            int count = 0;
            for (int i = 0; i < _activeVoices.Count; i++)
            {
                if (string.Equals(_activeVoices[i].ClipId, clipId, StringComparison.Ordinal))
                    count++;
            }
            return count;
        }

        private float ComputeEffectiveVolume(AudioChannel channel, float baseVolume)
        {
            if (_masterMuted || IsChannelMuted(channel)) return 0f;
            return Mathf.Clamp01(baseVolume) * GetChannelVolume(channel) * _masterVolume;
        }

        private void ApplyAllChannelVolumes()
        {
            for (int i = 0; i < _activeVoices.Count; i++)
            {
                var v = _activeVoices[i];
                if (v.Source != null)
                    v.Source.volume = ComputeEffectiveVolume(v.Channel, v.BaseVolume);
            }
        }

        private void ApplyChannelVolumes(AudioChannel channel)
        {
            for (int i = 0; i < _activeVoices.Count; i++)
            {
                var v = _activeVoices[i];
                if (v.Channel == channel && v.Source != null)
                    v.Source.volume = ComputeEffectiveVolume(channel, v.BaseVolume);
            }
        }

        private async UniTaskVoid FadeOutAndReleaseAsync(ActiveVoice voice, float duration, CancellationToken ct)
        {
            voice.FadeCts?.Cancel();
            if (duration > 0f && voice.Source != null)
                await FadeVolumeAsync(voice, voice.Source.volume, 0f, duration, ct);
            ReleaseVoice(voice);
        }

        private async UniTask FadeVolumeAsync(ActiveVoice voice, float from, float to, float duration, CancellationToken ct)
        {
            float elapsed = 0f;
            while (elapsed < duration && voice.Source != null && !ct.IsCancellationRequested)
            {
                elapsed += Time.unscaledDeltaTime;
                voice.Source.volume = Mathf.Lerp(from, to, Mathf.Clamp01(elapsed / duration));
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }
            if (voice.Source != null && !ct.IsCancellationRequested)
                voice.Source.volume = to;
        }

        private void ReleaseVoice(ActiveVoice voice)
        {
            if (!_activeVoices.Remove(voice)) return;
            if (_currentMusic == voice) _currentMusic = null;

            if (voice.FadeCts != null)
            {
                voice.FadeCts.Cancel();
                voice.FadeCts.Dispose();
                voice.FadeCts = null;
            }
            voice.FollowTarget = null;
            voice.HasFollowTarget = false;
            voice.AutoRecycle = false;
            voice.ClipId = null;

            if (voice.Source != null)
            {
                voice.Source.Stop();
                voice.Source.clip = null;
                voice.Source.loop = false;
                voice.Source.outputAudioMixerGroup = null;
                voice.Source.transform.localPosition = Vector3.zero;
                voice.Source.spatialBlend = 0f;
                _sourcePool.Push(voice.Source);
                voice.Source = null;
            }

            voice.ClipHandle.Dispose();
            voice.ClipHandle = default;

            if (_voicePool.Count < 64)
                _voicePool.Push(voice);
        }

        private void HandleAppPause(bool isPaused) => PauseAll(isPaused);

        private AudioSource RentSource() => _sourcePool.Count > 0 ? _sourcePool.Pop() : CreateSource(_activeVoices.Count);

        private AudioSource CreateSource(int index)
        {
            var go = new GameObject($"Voice_{index}");
            go.transform.SetParent(_audioRoot.transform, false);
            var src = go.AddComponent<AudioSource>();
            src.playOnAwake = false;
            return src;
        }

        private void SaveSettingsFireAndForget()
        {
            if (_storage == null) return;
            var data = new AudioSettingsData
            {
                MasterVolume = _masterVolume,
                MasterMuted = _masterMuted,
                Volumes = new Dictionary<AudioChannel, float>(_volumes),
                Muted = new Dictionary<AudioChannel, bool>(_muted)
            };
            _storage.SaveAsync(SettingsKey, data, StorageOptions.Prefs()).Forget();
        }
    }

    public sealed class AudioModuleInstaller : IModuleInstaller
    {
        private readonly AudioLibrarySO _library;
        private readonly int _initialPoolSize;

        public AudioModuleInstaller(AudioLibrarySO library = null, int initialPoolSize = 16)
        {
            _library = library;
            _initialPoolSize = initialPoolSize;
        }

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<IAudioService>(scope =>
            {
                scope.TryResolve<IStorageService>(out var storage);
                scope.TryResolve<AppBootstrapper>(out var boot);
                scope.TryResolve<ILogService>(out var log);
                return new AudioService(scope.Resolve<IAssetProvider>(), storage, _library, boot, log, _initialPoolSize);
            });
        }
    }
}
