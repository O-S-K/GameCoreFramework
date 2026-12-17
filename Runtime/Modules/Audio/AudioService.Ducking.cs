using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Audio
{
    public sealed partial class AudioService
    {
        // ===========================
        // DUCKING
        // ===========================

        private const int ChannelCount = 5;
        private const float DefaultDuckFade = 0.25f;

        // Current duck factor per channel (1 = not ducked), its target and the fade time in use.
        private readonly float[] _duck = { 1f, 1f, 1f, 1f, 1f };
        private readonly float[] _duckTarget = new float[ChannelCount];
        private readonly float[] _duckFade = { DefaultDuckFade, DefaultDuckFade, DefaultDuckFade, DefaultDuckFade, DefaultDuckFade };

        /// <summary>How far a channel is turned down right now by sounds that duck it: 1 = not at all.</summary>
        public float GetChannelDuck(AudioChannel channel) => _duck[(int)channel];

        private void TickDucking(float deltaTime)
        {
            for (int c = 0; c < ChannelCount; c++) _duckTarget[c] = 1f;
            for (int i = 0; i < _activeVoices.Count; i++)
            {
                var v = _activeVoices[i];
                if (v.DuckMask == AudioChannelMask.None || v.Finished || v.Paused || v.DelayRemaining > 0f) continue;
                for (int c = 0; c < ChannelCount; c++)
                {
                    if (((int)v.DuckMask & (1 << c)) == 0) continue;
                    if (v.DuckVolume < _duckTarget[c]) _duckTarget[c] = v.DuckVolume;
                    _duckFade[c] = v.DuckFade;
                }
            }

            for (int c = 0; c < ChannelCount; c++)
            {
                float current = _duck[c], target = _duckTarget[c];
                if (current == target) continue;
                float fade = _duckFade[c];
                _duck[c] = fade > 0f ? Mathf.MoveTowards(current, target, deltaTime / fade) : target;
                ApplyChannelVolumes((AudioChannel)c);
            }
        }
    }
}
