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
}
