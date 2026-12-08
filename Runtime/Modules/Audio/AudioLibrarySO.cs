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
        [Tooltip("Optional clip variations (e.g. footsteps/impacts). Randomly picks without repeating the previous clip.")]
        public AudioClip[] Variations;
        public string AddressablesKey;
        public AudioChannel Channel = AudioChannel.Sfx;
        [Range(0f, 1f)] public float DefaultVolume = 1f;
        [Range(0.1f, 3f)] public float Pitch = 1f;
        [Range(0f, 0.5f)] public float PitchVariance = 0f;
        [Min(0f)] public float CooldownSeconds = 0.04f;
        [Min(0)] public int MaxPolyphony = 4;
        public bool Loop = false;

        [Header("3D Spatial Defaults")]
        [Range(0f, 1f)] public float SpatialBlend = 0f;
        [Min(0.1f)] public float MinDistance = 1f;
        [Min(1f)] public float MaxDistance = 50f;
        public AudioRolloffMode RolloffMode = AudioRolloffMode.Logarithmic;
        [Range(0f, 5f)] public float DopplerLevel = 0f;

        [NonSerialized] private int _lastVariationIndex = -1;

        public AudioClip PickDirectOrVariationClip()
        {
            if (Variations != null && Variations.Length > 0)
            {
                if (Variations.Length == 1)
                    return Variations[0] != null ? Variations[0] : DirectClip;

                int idx = UnityEngine.Random.Range(0, Variations.Length);
                if (idx == _lastVariationIndex)
                    idx = (idx + 1) % Variations.Length;
                _lastVariationIndex = idx;

                if (Variations[idx] != null)
                    return Variations[idx];
            }

            return DirectClip;
        }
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

        private void OnValidate()
        {
            _entryLookup = null;
            _mixerLookup = null;
        }
    }
}
