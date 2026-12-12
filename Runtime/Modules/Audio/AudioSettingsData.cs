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
}
