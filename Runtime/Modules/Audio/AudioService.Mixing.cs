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
    }
}
