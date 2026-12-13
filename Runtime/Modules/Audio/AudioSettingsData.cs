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

    /// <summary>One playing voice as reported by AudioService.GetActiveVoices (editor tooling).</summary>
    public readonly struct AudioVoiceDebugInfo
    {
        public readonly int VoiceId;
        public readonly string ClipId;
        public readonly AudioChannel Channel;
        public readonly AudioSource Source;
        public readonly bool IsMusic;

        public AudioVoiceDebugInfo(int voiceId, string clipId, AudioChannel channel, AudioSource source, bool isMusic)
        {
            VoiceId = voiceId;
            ClipId = clipId;
            Channel = channel;
            Source = source;
            IsMusic = isMusic;
        }
    }
}
