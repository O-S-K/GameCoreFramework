using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Abstractions
{
    // ===========================
    // 7. AUDIO
    // ===========================
    public enum AudioChannel : byte
    {
        Music = 0,
        Sfx = 1,
        Ui = 2,
        Ambience = 3,
        Voice = 4
    }

    public struct AudioPlayOptions
    {
        public AudioChannel Channel;
        public float Volume;
        public float Pitch;
        public float PitchVariance;
        public bool Loop;
        public float FadeInSeconds;
        public float CooldownSeconds;
        public int MaxPolyphony;
        public Vector3? WorldPosition;
        public Transform FollowTarget;
        public float SpatialBlend;
        public float MinDistance;
        public float MaxDistance;
        public AudioRolloffMode RolloffMode;
        public float DopplerLevel;

        public static AudioPlayOptions DefaultSfx => new()
        {
            Channel = AudioChannel.Sfx,
            Volume = 1f,
            Pitch = 1f,
            PitchVariance = 0f,
            Loop = false,
            FadeInSeconds = 0f,
            CooldownSeconds = 0.04f,
            MaxPolyphony = 4,
            SpatialBlend = 0f,
            MinDistance = 1f,
            MaxDistance = 50f,
            RolloffMode = AudioRolloffMode.Logarithmic,
            DopplerLevel = 0f
        };

        public static AudioPlayOptions Default3D => new()
        {
            Channel = AudioChannel.Sfx,
            Volume = 1f,
            Pitch = 1f,
            PitchVariance = 0.05f,
            Loop = false,
            FadeInSeconds = 0f,
            CooldownSeconds = 0.04f,
            MaxPolyphony = 4,
            SpatialBlend = 1f,
            MinDistance = 2f,
            MaxDistance = 40f,
            RolloffMode = AudioRolloffMode.Logarithmic,
            DopplerLevel = 0f
        };

        public static AudioPlayOptions DefaultUi => new()
        {
            Channel = AudioChannel.Ui,
            Volume = 1f,
            Pitch = 1f,
            Loop = false,
            CooldownSeconds = 0.03f,
            MaxPolyphony = 3,
            SpatialBlend = 0f
        };

        public static AudioPlayOptions DefaultMusic => new()
        {
            Channel = AudioChannel.Music,
            Volume = 1f,
            Pitch = 1f,
            Loop = true,
            FadeInSeconds = 0.6f,
            SpatialBlend = 0f
        };
    }

    /// <summary>Internal voice control contract used by AudioPlaybackHandle (safe against pooled AudioSource reuse).</summary>
    public interface IAudioVoiceController
    {
        bool IsVoiceActive(int voiceId);
        void StopVoice(int voiceId, float fadeOutSeconds = 0f);
        void SetVoiceVolume(int voiceId, float volume);
        void SetVoicePitch(int voiceId, float pitch);
    }

    /// <summary>
    /// Lightweight, pool-safe handle to control an active sound (especially looping 3D/attached SFX).
    /// Calling Stop/SetVolume after the sound finishes or is recycled is a safe no-op.
    /// </summary>
    public readonly struct AudioPlaybackHandle
    {
        private readonly IAudioVoiceController _controller;
        private readonly int _voiceId;

        public AudioPlaybackHandle(IAudioVoiceController controller, int voiceId)
        {
            _controller = controller;
            _voiceId = voiceId;
        }

        public bool IsValid => _controller != null && _voiceId > 0;
        public bool IsPlaying => IsValid && _controller.IsVoiceActive(_voiceId);

        public void Stop(float fadeOutSeconds = 0f)
        {
            if (IsValid) _controller.StopVoice(_voiceId, fadeOutSeconds);
        }

        public void SetVolume(float volume)
        {
            if (IsValid) _controller.SetVoiceVolume(_voiceId, volume);
        }

        public void SetPitch(float pitch)
        {
            if (IsValid) _controller.SetVoicePitch(_voiceId, pitch);
        }

        public static AudioPlaybackHandle None => default;
    }

    public interface IAudioService : IDisposable
    {
        // Fire-and-forget shorthands (no .Forget() boilerplate needed)
        void Play(string clipKey, AudioPlayOptions? options = null);
        void PlayAtPosition(string clipKey, Vector3 position, AudioPlayOptions? options = null);
        void PlayAttached(string clipKey, Transform target, AudioPlayOptions? options = null);
        void PlayMusic(string clipKey, float crossFadeSeconds = 0.6f, float volume = 1f);

        // Direct AudioClip playback (play Inspector-assigned AudioClips without registering a key; returns pool-safe handle)
        AudioPlaybackHandle PlayClip(AudioClip clip, AudioPlayOptions? options = null);
        AudioPlaybackHandle PlayClipAtPosition(AudioClip clip, Vector3 position, AudioPlayOptions? options = null);
        AudioPlaybackHandle PlayClipAttached(AudioClip clip, Transform target, AudioPlayOptions? options = null);
        void PlayMusicClip(AudioClip clip, float crossFadeSeconds = 0.6f, float volume = 1f);

        // Async variants (awaitable when loading via Addressables or sequencing)
        UniTask PlayAsync(string clipKey, AudioPlayOptions? options = null, CancellationToken ct = default);
        UniTask PlayAtPositionAsync(string clipKey, Vector3 position, AudioPlayOptions? options = null, CancellationToken ct = default);
        UniTask<AudioPlaybackHandle> PlayAttachedAsync(string clipKey, Transform target, AudioPlayOptions? options = null, CancellationToken ct = default);
        UniTask PlayMusicAsync(string clipKey, float crossFadeSeconds = 0.6f, float volume = 1f, CancellationToken ct = default);
        UniTask StopChannelAsync(AudioChannel channel, float fadeOutSeconds = 0f, CancellationToken ct = default);

        void PauseChannel(AudioChannel channel, bool paused);
        void PauseAll(bool paused);

        void SetMasterVolume(float volume);
        float GetMasterVolume();
        void SetMasterMuted(bool muted);
        bool IsMasterMuted();

        void SetChannelVolume(AudioChannel channel, float volume);
        float GetChannelVolume(AudioChannel channel);
        void SetChannelMuted(AudioChannel channel, bool muted);
        bool IsChannelMuted(AudioChannel channel);
    }
}
