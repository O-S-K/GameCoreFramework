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

    /// <summary>Several channels at once, e.g. the channels a sound ducks.</summary>
    [Flags]
    public enum AudioChannelMask : byte
    {
        None = 0,
        Music = 1 << (int)AudioChannel.Music,
        Sfx = 1 << (int)AudioChannel.Sfx,
        Ui = 1 << (int)AudioChannel.Ui,
        Ambience = 1 << (int)AudioChannel.Ambience,
        Voice = 1 << (int)AudioChannel.Voice
    }

    /// <summary>What happens when a sound may not start because too many are playing (MaxPolyphony or a channel limit).</summary>
    public enum AudioVoiceSteal : byte
    {
        /// <summary>The new sound is dropped (the default).</summary>
        RejectNew = 0,
        /// <summary>The sound that started first makes room. Good for machine guns and rapid fire.</summary>
        StealOldest = 1,
        /// <summary>The sound farthest from the listener makes room; a new sound farther away than all others is dropped.</summary>
        StealFarthest = 2
    }

    public struct AudioPlayOptions
    {
        public AudioChannel Channel;
        public float Volume;
        /// <summary>Random volume offset per play, +/- this value.</summary>
        public float VolumeVariance;
        public float Pitch;
        public float PitchVariance;
        public bool Loop;
        /// <summary>When looping, overlaps the end of each pass with the start of the next for this long. 0 = plain loop.</summary>
        public float LoopCrossfadeSeconds;
        public float FadeInSeconds;
        public float CooldownSeconds;
        public int MaxPolyphony;
        /// <summary>Which sound gives way when MaxPolyphony or the channel's voice limit is reached.</summary>
        public AudioVoiceSteal VoiceSteal;
        /// <summary>
        /// Who plays the sound (a gun, a soldier). With an emitter the cooldown counts per emitter, so ten soldiers firing the
        /// same id each keep their own rhythm. Null = one cooldown for the whole id.
        /// </summary>
        public UnityEngine.Object Emitter;
        public Vector3? WorldPosition;
        public Transform FollowTarget;
        public float SpatialBlend;
        public float MinDistance;
        public float MaxDistance;
        public AudioRolloffMode RolloffMode;
        public float DopplerLevel;
        /// <summary>While this sound plays, these channels are turned down to <see cref="DuckVolume"/>.</summary>
        public AudioChannelMask DuckChannels;
        /// <summary>Volume of the ducked channels, 0..1.</summary>
        public float DuckVolume;
        /// <summary>Seconds to turn the ducked channels down, and back up after the sound.</summary>
        public float DuckFadeSeconds;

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
        void SetVoicePan(int voiceId, float pan);
        void PauseVoice(int voiceId, bool paused);
        void SeekVoice(int voiceId, float seconds);
        float GetVoiceTime(int voiceId);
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

        /// <summary>-1 left .. 1 right, added to the pan of the clip's settings. 2D sounds only.</summary>
        public void SetPan(float pan)
        {
            if (IsValid) _controller.SetVoicePan(_voiceId, pan);
        }

        public void Pause()
        {
            if (IsValid) _controller.PauseVoice(_voiceId, true);
        }

        public void Resume()
        {
            if (IsValid) _controller.PauseVoice(_voiceId, false);
        }

        /// <summary>Jumps to a position in seconds of the clip, kept inside its trimmed part.</summary>
        public void Seek(float seconds)
        {
            if (IsValid) _controller.SeekVoice(_voiceId, seconds);
        }

        /// <summary>Playback position in seconds of the clip, 0 when the sound has ended.</summary>
        public float Time => IsValid ? _controller.GetVoiceTime(_voiceId) : 0f;

        public static AudioPlaybackHandle None => default;
    }

    /// <summary>Marker for per-clip settings (implemented by GameCore.Audio.AudioClipEdit, which lives in the modules assembly).</summary>
    public interface IAudioClipEdit { }

    public interface IAudioService : IDisposable
    {
        // Fire-and-forget shorthands (no .Forget() boilerplate needed)
        // The handle is valid when the sound is in the AudioLibrarySO with a clip assigned (it starts at once); sounds loaded
        // through Addressables start later and return AudioPlaybackHandle.None: use PlayAttachedAsync for those.
        AudioPlaybackHandle Play(string clipKey, AudioPlayOptions? options = null);
        AudioPlaybackHandle PlayAtPosition(string clipKey, Vector3 position, AudioPlayOptions? options = null);
        AudioPlaybackHandle PlayAttached(string clipKey, Transform target, AudioPlayOptions? options = null);
        void PlayMusic(string clipKey, float crossFadeSeconds = 0.6f, float volume = 1f);

        // Direct AudioClip playback (play Inspector-assigned AudioClips without registering a key; returns pool-safe handle)
        // edit: optional trim / fades / pan / effects (GameCore.Audio.AudioClipEdit) applied to the clip.
        AudioPlaybackHandle PlayClip(AudioClip clip, AudioPlayOptions? options = null, IAudioClipEdit edit = null);
        AudioPlaybackHandle PlayClipAtPosition(AudioClip clip, Vector3 position, AudioPlayOptions? options = null, IAudioClipEdit edit = null);
        AudioPlaybackHandle PlayClipAttached(AudioClip clip, Transform target, AudioPlayOptions? options = null, IAudioClipEdit edit = null);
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
