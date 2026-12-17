using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Audio
{
    public enum AudioFxType : byte
    {
        LowPass = 0,
        HighPass = 1,
        Echo = 2,
        Reverb = 3,
        Chorus = 4,
        Distortion = 5
    }

    /// <summary>One effect of a clip. The meaning of A, B and C depends on the type, see <see cref="AudioFxRack.GetParameters"/>.</summary>
    [Serializable]
    public sealed class AudioFx
    {
        public AudioFxType Type;
        public bool Enabled = true;
        public float A;
        public float B;
        public float C;

        /// <summary>A new effect with usable default values.</summary>
        public static AudioFx Create(AudioFxType type)
        {
            var parameters = AudioFxRack.GetParameters(type);
            return new AudioFx
            {
                Type = type,
                A = parameters.Length > 0 ? parameters[0].Default : 0f,
                B = parameters.Length > 1 ? parameters[1].Default : 0f,
                C = parameters.Length > 2 ? parameters[2].Default : 0f
            };
        }

        public AudioFx Clone() => new() { Type = Type, Enabled = Enabled, A = A, B = B, C = C };
    }

    public readonly struct AudioFxParameter
    {
        public readonly string Name;
        public readonly float Min;
        public readonly float Max;
        public readonly float Default;

        public AudioFxParameter(string name, float min, float max, float defaultValue)
        {
            Name = name;
            Min = min;
            Max = max;
            Default = defaultValue;
        }
    }

    /// <summary>
    /// Applies a list of <see cref="AudioFx"/> to an AudioSource with Unity's built-in filter components. Components are
    /// added once and then only enabled / disabled, so pooled sources do not allocate after warm-up.
    /// One effect per type is heard (the last enabled one), in the order Unity processes the components, not the list
    /// order. Unity has no audio filters on WebGL: sounds play dry there.
    /// </summary>
    public static class AudioFxRack
    {
        private const float MaxTailSeconds = 5f;

        private static readonly AudioFxParameter[] s_LowPass = { new("Cutoff (Hz)", 10f, 22000f, 5000f), new("Resonance", 1f, 10f, 1f) };
        private static readonly AudioFxParameter[] s_HighPass = { new("Cutoff (Hz)", 10f, 22000f, 500f), new("Resonance", 1f, 10f, 1f) };
        private static readonly AudioFxParameter[] s_Echo = { new("Delay (ms)", 10f, 2000f, 250f), new("Decay", 0f, 0.95f, 0.4f), new("Wet", 0f, 1f, 0.5f) };
        private static readonly AudioFxParameter[] s_Reverb = { new("Preset", 1f, 26f, (float)AudioReverbPreset.Room) };
        private static readonly AudioFxParameter[] s_Chorus = { new("Depth", 0f, 1f, 0.03f), new("Rate (Hz)", 0f, 20f, 0.8f), new("Wet", 0f, 1f, 0.5f) };
        private static readonly AudioFxParameter[] s_Distortion = { new("Level", 0f, 1f, 0.5f) };

        /// <summary>Names, ranges and defaults of A, B and C (in that order) for an effect type.</summary>
        public static AudioFxParameter[] GetParameters(AudioFxType type)
        {
            switch (type)
            {
                case AudioFxType.LowPass: return s_LowPass;
                case AudioFxType.HighPass: return s_HighPass;
                case AudioFxType.Echo: return s_Echo;
                case AudioFxType.Reverb: return s_Reverb;
                case AudioFxType.Chorus: return s_Chorus;
                case AudioFxType.Distortion: return s_Distortion;
                default: return Array.Empty<AudioFxParameter>();
            }
        }

        /// <summary>Makes the source's filters match <paramref name="effects"/>; filters of types not in the list are switched off.</summary>
        public static void Apply(GameObject host, List<AudioFx> effects)
        {
            Clear(host);
            if (effects == null) return;
            for (int i = 0; i < effects.Count; i++)
            {
                var fx = effects[i];
                if (fx == null || !fx.Enabled) continue;
                switch (fx.Type)
                {
                    case AudioFxType.LowPass:
                        var low = Use<AudioLowPassFilter>(host);
                        low.cutoffFrequency = Mathf.Clamp(fx.A, 10f, 22000f);
                        low.lowpassResonanceQ = Mathf.Clamp(fx.B, 1f, 10f);
                        break;
                    case AudioFxType.HighPass:
                        var high = Use<AudioHighPassFilter>(host);
                        high.cutoffFrequency = Mathf.Clamp(fx.A, 10f, 22000f);
                        high.highpassResonanceQ = Mathf.Clamp(fx.B, 1f, 10f);
                        break;
                    case AudioFxType.Echo:
                        var echo = Use<AudioEchoFilter>(host);
                        echo.delay = Mathf.Clamp(fx.A, 10f, 2000f);
                        echo.decayRatio = Mathf.Clamp(fx.B, 0f, 0.95f);
                        echo.wetMix = Mathf.Clamp01(fx.C);
                        echo.dryMix = 1f;
                        break;
                    case AudioFxType.Reverb:
                        Use<AudioReverbFilter>(host).reverbPreset = ToPreset(fx.A);
                        break;
                    case AudioFxType.Chorus:
                        var chorus = Use<AudioChorusFilter>(host);
                        chorus.depth = Mathf.Clamp01(fx.A);
                        chorus.rate = Mathf.Clamp(fx.B, 0f, 20f);
                        chorus.wetMix1 = chorus.wetMix2 = chorus.wetMix3 = Mathf.Clamp01(fx.C);
                        break;
                    case AudioFxType.Distortion:
                        Use<AudioDistortionFilter>(host).distortionLevel = Mathf.Clamp01(fx.A);
                        break;
                }
            }
        }

        /// <summary>Applies the effects and the boost of a clip's settings.</summary>
        public static void Apply(GameObject host, AudioClipEdit edit)
        {
            Apply(host, edit != null ? edit.Effects : null);
            if (edit == null || edit.BoostDb <= 0f) return;
            var gain = Use<AudioGainFilter>(host);
            gain.Gain = edit.BoostGain;
        }

        /// <summary>Switches every filter on the source off.</summary>
        public static void Clear(GameObject host)
        {
            Disable<AudioGainFilter>(host);
            Disable<AudioLowPassFilter>(host);
            Disable<AudioHighPassFilter>(host);
            Disable<AudioEchoFilter>(host);
            Disable<AudioReverbFilter>(host);
            Disable<AudioChorusFilter>(host);
            Disable<AudioDistortionFilter>(host);
        }

        /// <summary>How long an echo or reverb keeps ringing after the clip itself has ended.</summary>
        public static float GetTailSeconds(List<AudioFx> effects)
        {
            float tail = 0f;
            if (effects == null) return tail;
            for (int i = 0; i < effects.Count; i++)
            {
                var fx = effects[i];
                if (fx == null || !fx.Enabled) continue;
                if (fx.Type == AudioFxType.Reverb) tail = Mathf.Max(tail, 2.5f);
                if (fx.Type != AudioFxType.Echo || fx.C <= 0f) continue;
                // Number of repeats until the echo has dropped by 40 dB.
                float decay = Mathf.Clamp(fx.B, 0f, 0.95f);
                float repeats = decay > 0.01f ? Mathf.Log(0.01f) / Mathf.Log(decay) : 1f;
                tail = Mathf.Max(tail, fx.A * 0.001f * Mathf.Max(1f, repeats));
            }
            return Mathf.Min(tail, MaxTailSeconds);
        }

        public static AudioReverbPreset ToPreset(float value) =>
            (AudioReverbPreset)Mathf.Clamp(Mathf.RoundToInt(value), (int)AudioReverbPreset.Generic, (int)AudioReverbPreset.Psychotic);

        private static T Use<T>(GameObject host) where T : Behaviour
        {
            if (!host.TryGetComponent(out T filter)) filter = host.AddComponent<T>();
            filter.enabled = true;
            return filter;
        }

        private static void Disable<T>(GameObject host) where T : Behaviour
        {
            if (host.TryGetComponent(out T filter)) filter.enabled = false;
        }
    }
}
