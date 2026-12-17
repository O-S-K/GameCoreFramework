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
                if (v.Channel == channel) SetVoicePaused(v, paused);
            }
        }

        public void PauseAll(bool paused)
        {
            for (int i = 0; i < _activeVoices.Count; i++)
            {
                SetVoicePaused(_activeVoices[i], paused);
            }
        }

        private void SetVoicePaused(ActiveVoice voice, bool paused)
        {
            // Resuming a sound that was never paused must not touch its schedules (that would move an intro's handover).
            if (voice.Source == null || voice.Paused == paused) return;
            voice.Paused = paused;
            if (paused) voice.Source.Pause();
            else voice.Source.UnPause();
            if (voice.IntroSource != null)
            {
                if (paused) voice.IntroSource.Pause();
                else voice.IntroSource.UnPause();
            }
            if (voice.TailSource != null)
            {
                if (paused) voice.TailSource.Pause();
                else voice.TailSource.UnPause();
            }
            if (!_listenerPaused) HoldSchedules(voice, paused);
        }

        /// <summary>
        /// The audio clock keeps running while a sound is paused, so anything scheduled on it would fire at the wrong moment:
        /// on hold the pending next pass is dropped, the intro's handover is held back and the scheduled end moved away;
        /// on release they are set again from where the sound stands.
        /// </summary>
        private void HoldSchedules(ActiveVoice voice, bool hold)
        {
            if (!voice.Managed || voice.Source == null) return;
            if (hold) CancelSeam(voice);
            if (voice.IntroSource != null) RescheduleAfterIntro(voice, hold);
            if (voice.Source.loop || voice.IntroSource != null) return;
            if (hold) voice.Source.SetScheduledEndTime(AudioSettings.dspTime + NoScheduledEnd);
            else ScheduleEnd(voice, voice.Source.time);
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
