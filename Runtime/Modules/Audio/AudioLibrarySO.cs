using System;
using System.Collections.Generic;
using GameCore.Abstractions;
using UnityEngine;
using UnityEngine.Audio;

namespace GameCore.Audio
{
    [Serializable]
    public sealed class AudioClipEntry
    {
        public string Id;
        public AudioClip DirectClip;
        [Tooltip("Optional clip variations (e.g. footsteps/impacts). Clip Play Mode decides which one is played.")]
        public AudioClip[] Variations;
        [Tooltip("How the next variation is picked.")]
        public AudioClipPlayMode ClipPlayMode = AudioClipPlayMode.RandomNoRepeat;
        [Tooltip("Per-clip trim, fades, delay, volume, pan, pitch, automation and effects. Edit them in GameCore > Audio > Audio Editor.")]
        public List<AudioClipEdit> ClipEdits = new();
        public string AddressablesKey;
        public AudioChannel Channel = AudioChannel.Sfx;
        [Range(0f, 1f)] public float DefaultVolume = 1f;
        [Range(0f, 0.5f)] public float VolumeVariance = 0f;
        [Range(0.1f, 3f)] public float Pitch = 1f;
        [Range(0f, 0.5f)] public float PitchVariance = 0f;
        [Min(0f)] public float CooldownSeconds = 0.04f;
        [Min(0)] public int MaxPolyphony = 4;
        [Tooltip("Which sound gives way when Max Polyphony or the channel's voice limit is reached.")]
        public AudioVoiceSteal VoiceSteal = AudioVoiceSteal.RejectNew;
        public bool Loop = false;
        [Tooltip("When looping, overlaps the end of each pass with the start of the next for this many seconds, which hides the seam of clips not authored as loops. 0 = plain loop.")]
        [Min(0f)] public float LoopCrossfadeSeconds = 0f;

        [Header("Intro / Outro")]
        [Tooltip("Played once before the clip. Only when played by id.")]
        public AudioClip IntroClip;
        [Tooltip("Played when the sound is stopped (handle.Stop, StopChannelAsync), instead of cutting it. A second Stop cuts the outro.")]
        public AudioClip OutroClip;

        [Header("Ducking")]
        [Tooltip("While this sound plays, these channels are turned down. Sounds that duck are never ducked themselves.")]
        public AudioChannelMask DuckChannels = AudioChannelMask.None;
        [Range(0f, 1f)] public float DuckVolume = 0.3f;
        [Min(0f)] public float DuckFadeSeconds = 0.25f;

        [Header("3D Spatial Defaults")]
        [Range(0f, 1f)] public float SpatialBlend = 0f;
        [Min(0.1f)] public float MinDistance = 1f;
        [Min(1f)] public float MaxDistance = 50f;
        public AudioRolloffMode RolloffMode = AudioRolloffMode.Logarithmic;
        [Range(0f, 5f)] public float DopplerLevel = 0f;

        [NonSerialized] private int _lastVariationIndex = -1;
        [NonSerialized] private List<int> _shuffleBag;

        /// <summary>True when a clip is assigned directly (as DirectClip or a variation), so no Addressables load is needed.</summary>
        public bool HasDirectClip
        {
            get
            {
                if (DirectClip != null) return true;
                if (Variations == null) return false;
                for (int i = 0; i < Variations.Length; i++)
                    if (Variations[i] != null) return true;
                return false;
            }
        }

        public AudioClip PickDirectOrVariationClip()
        {
            int index = PickVariationIndex();
            return index >= 0 ? Variations[index] : DirectClip;
        }

        /// <summary>Settings of a clip of this entry, or null when it has none.</summary>
        public AudioClipEdit GetClipEdit(AudioClip clip)
        {
            if (clip == null || ClipEdits == null) return null;
            for (int i = 0; i < ClipEdits.Count; i++)
            {
                var edit = ClipEdits[i];
                if (edit != null && edit.Clip == clip) return edit;
            }
            return null;
        }

        /// <summary>Settings for the clip loaded by <see cref="AddressablesKey"/>, or null.</summary>
        public AudioClipEdit GetKeyEdit()
        {
            if (string.IsNullOrEmpty(AddressablesKey) || ClipEdits == null) return null;
            for (int i = 0; i < ClipEdits.Count; i++)
            {
                var edit = ClipEdits[i];
                if (edit != null && edit.Clip == null && edit.AddressablesKey == AddressablesKey) return edit;
            }
            return null;
        }

        /// <summary>
        /// Drops settings of clips this entry no longer uses, so they do not keep those clips in the build.
        /// Settings whose clip is missing are kept: the file may come back.
        /// </summary>
        public void PruneClipEdits()
        {
            if (ClipEdits == null) return;
            for (int i = ClipEdits.Count - 1; i >= 0; i--)
            {
                var edit = ClipEdits[i];
                if (edit == null || edit.Clip == null || edit.Clip == DirectClip) continue;
                if (Variations == null || Array.IndexOf(Variations, edit.Clip) < 0) ClipEdits.RemoveAt(i);
            }
        }

        /// <summary>Index of the next variation, or -1 to play <see cref="DirectClip"/>.</summary>
        private int PickVariationIndex()
        {
            int count = Variations != null ? Variations.Length : 0;
            if (count == 0) return -1;

            int index;
            switch (count == 1 ? AudioClipPlayMode.First : ClipPlayMode)
            {
                case AudioClipPlayMode.First:
                    index = 0;
                    break;
                case AudioClipPlayMode.Sequence:
                    index = (_lastVariationIndex + 1) % count;
                    break;
                case AudioClipPlayMode.Shuffle:
                    index = PickFromShuffleBag(count);
                    break;
                case AudioClipPlayMode.WeightedRandom:
                    index = PickByWeight(count);
                    break;
                default:
                    index = UnityEngine.Random.Range(0, count);
                    if (index == _lastVariationIndex) index = (index + 1) % count;
                    break;
            }

            _lastVariationIndex = index;
            return index >= 0 && Variations[index] != null ? index : -1;
        }

        private int PickFromShuffleBag(int count)
        {
            _shuffleBag ??= new List<int>(count);
            for (int i = _shuffleBag.Count - 1; i >= 0; i--)
                if (_shuffleBag[i] >= count) _shuffleBag.RemoveAt(i);
            bool refilled = _shuffleBag.Count == 0;
            if (refilled)
            {
                for (int i = 0; i < count; i++) _shuffleBag.Add(i);
            }

            int slot = UnityEngine.Random.Range(0, _shuffleBag.Count);
            // Do not let the first clip of a new round repeat the last one of the previous round.
            if (refilled && _shuffleBag[slot] == _lastVariationIndex) slot = (slot + 1) % _shuffleBag.Count;
            int index = _shuffleBag[slot];
            _shuffleBag.RemoveAt(slot);
            return index;
        }

        private int PickByWeight(int count)
        {
            int total = 0;
            for (int i = 0; i < count; i++) total += WeightOf(i);
            if (total <= 0) return UnityEngine.Random.Range(0, count);

            int roll = UnityEngine.Random.Range(0, total);
            for (int i = 0; i < count; i++)
            {
                roll -= WeightOf(i);
                if (roll < 0) return i;
            }
            return count - 1;
        }

        private int WeightOf(int variation)
        {
            if (Variations[variation] == null) return 0;
            var edit = GetClipEdit(Variations[variation]);
            return edit != null ? Mathf.Max(0, edit.Weight) : 1;
        }
    }

    /// <summary>At most this many sounds play on a channel at once.</summary>
    [Serializable]
    public struct ChannelVoiceLimit
    {
        public AudioChannel Channel;
        [Min(0)] public int MaxVoices;
        public AudioVoiceSteal Steal;
    }

    [Serializable]
    public struct ChannelMixerBinding
    {
        public AudioChannel Channel;
        public AudioMixerGroup MixerGroup;
    }

    /// <summary>
    /// Inspector-friendly audio library supporting both direct AudioClips and Addressables keys,
    /// plus AudioMixerGroup routing per channel.
    /// </summary>
    [CreateAssetMenu(fileName = "AudioLibrarySO", menuName = "GameCore/Audio/Audio Library")]
    public sealed class AudioLibrarySO : ScriptableObject
    {
        public AudioMixer MasterMixer;
        public List<ChannelMixerBinding> ChannelMixers = new();
        [Tooltip("Optional cap on how many sounds play at once per channel (0 or no row = no cap).")]
        public List<ChannelVoiceLimit> VoiceLimits = new();
        public List<AudioClipEntry> Entries = new();

        private Dictionary<string, AudioClipEntry> _entryLookup;
        private Dictionary<AudioChannel, AudioMixerGroup> _mixerLookup;

        public bool TryGetEntry(string id, out AudioClipEntry entry)
        {
            BuildLookupsIfNeeded();
            return _entryLookup.TryGetValue(id, out entry);
        }

        public AudioMixerGroup GetMixerGroup(AudioChannel channel)
        {
            BuildLookupsIfNeeded();
            return _mixerLookup.TryGetValue(channel, out var group) ? group : null;
        }

        private void BuildLookupsIfNeeded()
        {
            if (_entryLookup != null) return;
            _entryLookup = new Dictionary<string, AudioClipEntry>(Entries.Count);
            for (int i = 0; i < Entries.Count; i++)
            {
                var e = Entries[i];
                if (e != null && !string.IsNullOrEmpty(e.Id))
                    _entryLookup[e.Id] = e;
            }

            _mixerLookup = new Dictionary<AudioChannel, AudioMixerGroup>(ChannelMixers.Count);
            for (int i = 0; i < ChannelMixers.Count; i++)
                _mixerLookup[ChannelMixers[i].Channel] = ChannelMixers[i].MixerGroup;
        }

        /// <summary>
        /// Forgets the cached id and mixer lookups and makes a running AudioService re-read VoiceLimits. Call it after changing
        /// Entries, ChannelMixers or VoiceLimits from code.
        /// </summary>
        public void InvalidateLookups()
        {
            _entryLookup = null;
            _mixerLookup = null;
            Version++;
        }

        /// <summary>Goes up on every <see cref="InvalidateLookups"/> (and every edit in the Inspector).</summary>
        [NonSerialized] public int Version;

        private void OnValidate()
        {
            InvalidateLookups();
            for (int i = 0; i < Entries.Count; i++) Entries[i]?.PruneClipEdits();
        }
    }
}
