using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Audio
{
    public sealed partial class AudioService
    {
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
            bool loadedByKey = clip == null;
            if (loadedByKey)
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

            var edit = loadedByKey ? entry?.GetKeyEdit() : entry?.GetClipEdit(clip);
            return SpawnAndPlayVoice(clipKey, clip, clipHandle, opt, edit, entry);
        }

        private ActiveVoice PlayDirectClipInternal(AudioClip clip, AudioPlayOptions opt, AudioClipEdit edit = null)
        {
            string clipId = GetDirectClipId(clip);
            if (!PassRateAndPolyphonyLimits(clipId, opt))
                return null;

            return SpawnAndPlayVoice(clipId, clip, default, opt, edit);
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
            var cooldownKey = (clipId, opt.Emitter != null ? opt.Emitter.GetHashCode() : 0);
            if (opt.CooldownSeconds > 0f && _lastPlayedTime.TryGetValue(cooldownKey, out float lastTime))
            {
                if (Time.unscaledTime - lastTime < opt.CooldownSeconds)
                    return false;
            }

            if (!MakeRoom(clipId, opt)) return false;

            if (opt.CooldownSeconds > 0f)
            {
                if (_lastPlayedTime.Count >= CooldownTableTrimSize) TrimCooldownTable();
                _lastPlayedTime[cooldownKey] = Time.unscaledTime;
            }
            return true;
        }

        private const int CooldownTableTrimSize = 512;
        private const float CooldownForgetSeconds = 30f;
        private readonly List<(string, int)> _staleCooldowns = new();

        /// <summary>Forgets cooldowns that ran out long ago, so emitters that come and go (bullets, enemies) do not pile up.</summary>
        private void TrimCooldownTable()
        {
            float forgetBefore = Time.unscaledTime - CooldownForgetSeconds;
            _staleCooldowns.Clear();
            foreach (var pair in _lastPlayedTime)
                if (pair.Value < forgetBefore) _staleCooldowns.Add(pair.Key);
            for (int i = 0; i < _staleCooldowns.Count; i++) _lastPlayedTime.Remove(_staleCooldowns[i]);
        }

        private ActiveVoice SpawnAndPlayVoice(string clipId, AudioClip clip, AssetHandle<AudioClip> clipHandle, AudioPlayOptions opt, AudioClipEdit edit = null, AudioClipEntry entry = null)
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

            var voice = _voicePool.Count > 0 ? _voicePool.Pop() : new ActiveVoice();
            voice.VoiceId = _nextVoiceId++;
            voice.ClipId = clipId;
            voice.Source = source;
            voice.Channel = opt.Channel;
            voice.BaseVolume = opt.VolumeVariance > 0f
                ? Mathf.Clamp01(opt.Volume + UnityEngine.Random.Range(-opt.VolumeVariance, opt.VolumeVariance))
                : opt.Volume;
            voice.BasePitch = source.pitch;
            voice.FadeGain = opt.FadeInSeconds > 0f ? 0f : 1f;
            voice.BasePan = 0f;
            voice.DuckMask = opt.DuckChannels;
            voice.DuckVolume = Mathf.Clamp01(opt.DuckVolume);
            voice.DuckFade = Mathf.Max(0f, opt.DuckFadeSeconds);
            voice.Outro = entry?.OutroClip;
            source.priority = PriorityFor(opt.Channel, source);
            voice.FollowTarget = opt.FollowTarget;
            voice.HasFollowTarget = hasFollowTarget;
            voice.ClipHandle = clipHandle;
            voice.FadeCts = null;
            voice.AutoRecycle = !opt.Loop;
            voice.ExpireAtUnscaledTime = !opt.Loop
                ? Time.unscaledTime + (clip.length / Mathf.Max(0.05f, Mathf.Abs(source.pitch))) + 0.05f
                : 0f;

            bool edited = edit != null && edit.ChangesPlayback;
            AudioClip intro = entry?.IntroClip;
            if (edited || intro != null || voice.Outro != null || (opt.Loop && opt.LoopCrossfadeSeconds > 0f))
                BeginManagedVoice(voice, clip, edited ? edit : null, opt);
            ApplyVoiceVolume(voice);
            if (intro != null)
            {
                StartWithIntro(voice, intro);
            }
            else if (voice.DelayRemaining <= 0f)
            {
                source.Play();
                if (voice.Managed) ScheduleEnd(voice, voice.RegionStart);
            }
            _activeVoices.Add(voice);

            if (opt.FadeInSeconds > 0f)
            {
                voice.FadeCts = new CancellationTokenSource();
                FadeGainAsync(voice, 1f, opt.FadeInSeconds, voice.FadeCts.Token).Forget();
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
                    VolumeVariance = entry.VolumeVariance,
                    Pitch = entry.Pitch,
                    PitchVariance = entry.PitchVariance,
                    CooldownSeconds = entry.CooldownSeconds,
                    MaxPolyphony = entry.MaxPolyphony,
                    VoiceSteal = entry.VoiceSteal,
                    Loop = entry.Loop,
                    LoopCrossfadeSeconds = entry.LoopCrossfadeSeconds,
                    DuckChannels = entry.DuckChannels,
                    DuckVolume = entry.DuckVolume,
                    DuckFadeSeconds = entry.DuckFadeSeconds,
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
                if (!_activeVoices[i].Stealing && string.Equals(_activeVoices[i].ClipId, clipId, StringComparison.Ordinal))
                    count++;
            }
            return count;
        }

        private float ComputeEffectiveVolume(AudioChannel channel, float baseVolume)
        {
            if (_masterMuted || IsChannelMuted(channel)) return 0f;
            return Mathf.Clamp01(baseVolume) * GetChannelVolume(channel) * _masterVolume;
        }

        private float ComputeEffectiveVolume(ActiveVoice voice)
        {
            float volume = ComputeEffectiveVolume(voice.Channel, voice.BaseVolume);
            // A sound that ducks others is never ducked itself (a voice line ducking the Voice channel stays audible).
            return voice.DuckMask == AudioChannelMask.None ? volume * _duck[(int)voice.Channel] : volume;
        }

        private void ApplyAllChannelVolumes()
        {
            for (int i = 0; i < _activeVoices.Count; i++)
            {
                ApplyVoiceVolume(_activeVoices[i]);
            }
        }

        private void ApplyChannelVolumes(AudioChannel channel)
        {
            for (int i = 0; i < _activeVoices.Count; i++)
            {
                var v = _activeVoices[i];
                if (v.Channel == channel) ApplyVoiceVolume(v);
            }
        }

        private async UniTaskVoid FadeOutAndReleaseAsync(ActiveVoice voice, float duration, CancellationToken ct)
        {
            int voiceId = voice.VoiceId;
            voice.FadeCts?.Cancel();
            if (duration > 0f && voice.Source != null)
                await FadeGainAsync(voice, 0f, duration, ct);
            // The voice may have ended by itself during the fade and already play another sound.
            if (voice.VoiceId == voiceId) ReleaseVoice(voice);
        }

        /// <summary>Moves the fade factor of a voice; channel volume, mute and clip envelope stay live during the fade.</summary>
        private async UniTask FadeGainAsync(ActiveVoice voice, float to, float duration, CancellationToken ct)
        {
            int voiceId = voice.VoiceId;
            float from = voice.FadeGain;
            float elapsed = 0f;
            while (elapsed < duration && voice.VoiceId == voiceId && voice.Source != null && !ct.IsCancellationRequested)
            {
                elapsed += Time.unscaledDeltaTime;
                voice.FadeGain = Mathf.Lerp(from, to, Mathf.Clamp01(elapsed / duration));
                ApplyVoiceVolume(voice);
                // Cancellation ends the fade early instead of throwing, so callers always get to release the voice.
                if (await UniTask.Yield(PlayerLoopTiming.Update, ct).SuppressCancellationThrow()) return;
            }
            if (voice.VoiceId != voiceId || voice.Source == null || ct.IsCancellationRequested) return;
            voice.FadeGain = to;
            ApplyVoiceVolume(voice);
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

            voice.VoiceId = 0;
            voice.FadeGain = 1f;
            voice.EnvelopeGain = 1f;
            voice.BasePitch = 1f;
            voice.EditPitch = 1f;
            voice.Paused = false;
            voice.Managed = false;
            voice.Edit = null;
            voice.Finished = false;
            voice.DelayRemaining = 0f;
            voice.BasePan = 0f;
            voice.DuckMask = AudioChannelMask.None;
            voice.Outro = null;
            voice.InOutro = false;
            voice.Stealing = false;
            voice.Seam = false;

            if (voice.IntroSource != null) ReturnSource(voice.IntroSource);
            voice.IntroSource = null;
            if (voice.Source != null) ReturnSource(voice.Source);
            if (voice.TailSource != null) ReturnSource(voice.TailSource);
            voice.Source = null;
            voice.TailSource = null;

            voice.ClipHandle.Dispose();
            voice.ClipHandle = default;

            if (_voicePool.Count < 64)
                _voicePool.Push(voice);
        }

        private void ReturnSource(AudioSource source)
        {
            source.Stop();
            source.clip = null;
            source.loop = false;
            source.outputAudioMixerGroup = null;
            source.transform.localPosition = Vector3.zero;
            source.spatialBlend = 0f;
            source.panStereo = 0f;
            source.priority = 128;
            AudioFxRack.Clear(source.gameObject);
            _sourcePool.Push(source);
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
}
