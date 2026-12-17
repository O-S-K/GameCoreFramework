using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Audio
{
    /// <summary>How an entry with several clips picks the next one.</summary>
    public enum AudioClipPlayMode : byte
    {
        /// <summary>Random, never the same clip twice in a row (the default).</summary>
        RandomNoRepeat = 0,
        /// <summary>Random by <see cref="AudioClipEdit.Weight"/>; may repeat.</summary>
        WeightedRandom = 1,
        /// <summary>Random order, every clip is played once before any is repeated.</summary>
        Shuffle = 2,
        /// <summary>First to last, then from the start again.</summary>
        Sequence = 3,
        /// <summary>Always the first clip.</summary>
        First = 4
    }

    public enum AudioAutomationTarget : byte
    {
        /// <summary>Multiplies the volume, 0..1.</summary>
        Volume = 0,
        /// <summary>Added to the pan, -1..1.</summary>
        Pan = 1,
        /// <summary>Multiplies the pitch, 0.1..3.</summary>
        Pitch = 2
    }

    /// <summary>One curve over the audible part of a clip. The curve's time axis is 0 (start) to 1 (end).</summary>
    [Serializable]
    public sealed class AudioAutomationLane
    {
        public AudioAutomationTarget Target;
        public bool Enabled = true;
        public AnimationCurve Curve = AnimationCurve.Constant(0f, 1f, 1f);
    }

    /// <summary>
    /// Non-destructive settings of one clip inside an <see cref="AudioClipEntry"/>: trim, fades, delay, volume, pan, pitch,
    /// automation and effects. They are applied while the clip plays; the audio file is never modified.
    /// All times are seconds of the source clip (before pitch).
    /// </summary>
    [Serializable]
    public sealed class AudioClipEdit : GameCore.Abstractions.IAudioClipEdit
    {
        /// <summary>The audible part never gets shorter than this, whatever the trims say.</summary>
        public const float MinRegionSeconds = 0.01f;

        public AudioClip Clip;
        [Tooltip("Set instead of Clip for a sound loaded by its Addressables key: these settings apply to the clip loaded under this key.")]
        public string AddressablesKey;
        [Range(0f, 1f)] public float Volume = 1f;
        [Tooltip("Makes the clip louder than it is, in dB. Uses an audio filter: no effect on WebGL. Watch for clipping.")]
        [Range(0f, 12f)] public float BoostDb = 0f;
        [Range(-1f, 1f)] public float Pan = 0f;
        [Range(0.1f, 3f)] public float Pitch = 1f;
        [Tooltip("Silence before the clip starts.")]
        [Min(0f)] public float Delay = 0f;
        [Tooltip("Seconds cut off the beginning.")]
        [Min(0f)] public float TrimStart = 0f;
        [Tooltip("Seconds cut off the end.")]
        [Min(0f)] public float TrimEnd = 0f;
        [Tooltip("On a looping sound the fade in is only heard on the first pass.")]
        [Min(0f)] public float FadeIn = 0f;
        [Tooltip("Ignored while the sound loops.")]
        [Min(0f)] public float FadeOut = 0f;
        [Tooltip("Relative chance of being picked in WeightedRandom mode.")]
        [Min(0)] public int Weight = 1;
        public List<AudioAutomationLane> Automation = new();
        public List<AudioFx> Effects = new();

        /// <summary>True when nothing differs from a clip without settings.</summary>
        public bool IsDefault => Weight == 1 && !ChangesPlayback;

        /// <summary>True when the clip sounds different from the plain clip (the weight alone does not count).</summary>
        public bool ChangesPlayback =>
            Volume != 1f || BoostDb > 0f || Pan != 0f || (Pitch != 1f && Pitch > 0f) || Delay > 0f || TrimStart > 0f || TrimEnd > 0f ||
            FadeIn > 0f || FadeOut > 0f || (Automation != null && Automation.Count > 0) || (Effects != null && Effects.Count > 0);

        public bool HasEffects
        {
            get
            {
                if (Effects == null) return false;
                for (int i = 0; i < Effects.Count; i++)
                    if (Effects[i] != null && Effects[i].Enabled) return true;
                return false;
            }
        }

        /// <summary>True when the clip needs filters on its AudioSource: effects or a boost.</summary>
        public bool NeedsFilters => HasEffects || BoostDb > 0f;

        /// <summary>Linear factor of <see cref="BoostDb"/>: 1 at 0 dB, about 2 at +6 dB, about 4 at +12 dB.</summary>
        public float BoostGain => BoostDb > 0f ? Mathf.Pow(10f, Mathf.Min(BoostDb, 12f) / 20f) : 1f;

        /// <summary>The audible part of a clip of <paramref name="clipLength"/> seconds. Trims that would leave nothing are limited.</summary>
        public void GetRegion(float clipLength, out float start, out float end)
        {
            float minimum = Mathf.Min(MinRegionSeconds, clipLength);
            start = Mathf.Clamp(TrimStart, 0f, clipLength - minimum);
            end = Mathf.Clamp(clipLength - Mathf.Max(0f, TrimEnd), start + minimum, clipLength);
        }

        /// <summary>
        /// Volume multiplier at <paramref name="position"/> seconds after the region start: clip volume, fades and the
        /// volume lanes.
        /// </summary>
        public float EvaluateGain(float position, float regionLength, bool applyFadeIn = true, bool applyFadeOut = true)
        {
            float gain = Mathf.Clamp01(Volume);
            if (applyFadeIn && FadeIn > 0f) gain *= Mathf.Clamp01(position / FadeIn);
            if (applyFadeOut && FadeOut > 0f) gain *= Mathf.Clamp01((regionLength - position) / FadeOut);
            return gain * Mathf.Clamp01(Automate(AudioAutomationTarget.Volume, position, regionLength, 1f));
        }

        public float EvaluatePan(float position, float regionLength) =>
            Mathf.Clamp(Pan + Automate(AudioAutomationTarget.Pan, position, regionLength, 0f), -1f, 1f);

        public float EvaluatePitch(float position, float regionLength) =>
            (Pitch > 0f ? Pitch : 1f) * Mathf.Clamp(Automate(AudioAutomationTarget.Pitch, position, regionLength, 1f), 0.1f, 3f);

        private float Automate(AudioAutomationTarget target, float position, float regionLength, float neutral)
        {
            if (Automation == null || Automation.Count == 0) return neutral;
            float t = regionLength > 0f ? Mathf.Clamp01(position / regionLength) : 0f;
            float value = neutral;
            for (int i = 0; i < Automation.Count; i++)
            {
                var lane = Automation[i];
                if (lane == null || !lane.Enabled || lane.Target != target || lane.Curve == null || lane.Curve.length == 0) continue;
                float sample = lane.Curve.Evaluate(t);
                if (target == AudioAutomationTarget.Pan) value += sample;
                else value *= sample;
            }
            return value;
        }

        /// <summary>Copies every setting of <paramref name="source"/> except the clip it belongs to.</summary>
        public void CopySettingsFrom(AudioClipEdit source)
        {
            Volume = source.Volume;
            BoostDb = source.BoostDb;
            Pan = source.Pan;
            Pitch = source.Pitch;
            Delay = source.Delay;
            TrimStart = source.TrimStart;
            TrimEnd = source.TrimEnd;
            FadeIn = source.FadeIn;
            FadeOut = source.FadeOut;
            Weight = source.Weight;
            Automation = new List<AudioAutomationLane>();
            if (source.Automation != null)
            {
                foreach (var lane in source.Automation)
                {
                    if (lane == null) continue;
                    var curve = new AnimationCurve(lane.Curve != null ? lane.Curve.keys : Array.Empty<Keyframe>());
                    if (lane.Curve != null)
                    {
                        curve.preWrapMode = lane.Curve.preWrapMode;
                        curve.postWrapMode = lane.Curve.postWrapMode;
                    }
                    Automation.Add(new AudioAutomationLane { Target = lane.Target, Enabled = lane.Enabled, Curve = curve });
                }
            }
            Effects = new List<AudioFx>();
            if (source.Effects != null)
            {
                foreach (var fx in source.Effects)
                    if (fx != null) Effects.Add(fx.Clone());
            }
        }

        public AudioClipEdit Clone()
        {
            var copy = new AudioClipEdit { Clip = Clip, AddressablesKey = AddressablesKey };
            copy.CopySettingsFrom(this);
            return copy;
        }
    }
}
