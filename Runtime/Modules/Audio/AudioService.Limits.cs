using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Audio
{
    public sealed partial class AudioService
    {
        // ===========================
        // VOICE LIMITS, STEALING & DISTANCE PRIORITY
        // ===========================

        /// <summary>A stolen sound fades out this fast instead of being cut, which would click.</summary>
        private const float StealFadeSeconds = 0.03f;
        private const float ListenerSearchInterval = 1f;

        private readonly int[] _channelLimit = new int[ChannelCount];
        private readonly AudioVoiceSteal[] _channelSteal = new AudioVoiceSteal[ChannelCount];
        private Transform _listener;
        private bool _listenerPaused;
        private int _libraryVersion = -1;
        private bool _listenerPinned;
        private float _nextListenerSearch;

        /// <summary>
        /// At most <paramref name="maxVoices"/> sounds on the channel at once (0 = no limit), <paramref name="steal"/> decides who
        /// gives way. The library's VoiceLimits replace these values again whenever the library is edited (InvalidateLookups).
        /// </summary>
        public void SetChannelVoiceLimit(AudioChannel channel, int maxVoices, AudioVoiceSteal steal = AudioVoiceSteal.StealFarthest)
        {
            _channelLimit[(int)channel] = Mathf.Max(0, maxVoices);
            _channelSteal[(int)channel] = steal;
        }

        public int GetChannelVoiceLimit(AudioChannel channel) => _channelLimit[(int)channel];

        /// <summary>Takes the limits from the library; runs at start and whenever the library was edited (InvalidateLookups).</summary>
        private void ApplyLibraryVoiceLimits()
        {
            if (_library == null) return;
            _libraryVersion = _library.Version;
            for (int c = 0; c < ChannelCount; c++)
            {
                _channelLimit[c] = 0;
                _channelSteal[c] = AudioVoiceSteal.RejectNew;
            }
            if (_library.VoiceLimits == null) return;
            foreach (var limit in _library.VoiceLimits)
                SetChannelVoiceLimit(limit.Channel, limit.MaxVoices, limit.Steal);
        }

        /// <summary>Sounds playing on a channel right now, not counting those fading out to make room.</summary>
        public int GetChannelVoiceCount(AudioChannel channel)
        {
            int count = 0;
            for (int i = 0; i < _activeVoices.Count; i++)
                if (_activeVoices[i].Channel == channel && !_activeVoices[i].Stealing) count++;
            return count;
        }

        /// <summary>
        /// The transform distances are measured from (StealFarthest and AudioSource.priority). By default the first
        /// AudioListener in the scene, looked up again at most once per second while there is none.
        /// </summary>
        public void SetListener(Transform listener)
        {
            _listener = listener;
            _listenerPinned = listener != null;
        }

        /// <summary>Frees a slot for the new sound when the id or its channel is full. False when the new sound must be dropped.</summary>
        private bool MakeRoom(string clipId, AudioPlayOptions opt)
        {
            float distance = DistanceOf(opt);
            if (opt.MaxPolyphony > 0 && CountActiveVoices(clipId) >= opt.MaxPolyphony &&
                !Steal(opt.VoiceSteal, distance, clipId, opt.Channel, byClip: true))
                return false;

            int limit = _channelLimit[(int)opt.Channel];
            if (limit > 0 && GetChannelVoiceCount(opt.Channel) >= limit &&
                !Steal(_channelSteal[(int)opt.Channel], distance, clipId, opt.Channel, byClip: false))
                return false;
            return true;
        }

        private bool Steal(AudioVoiceSteal mode, float newDistance, string clipId, AudioChannel channel, bool byClip)
        {
            if (mode == AudioVoiceSteal.RejectNew) return false;

            ActiveVoice victim = null;
            float victimDistance = -1f;
            for (int i = 0; i < _activeVoices.Count; i++)
            {
                var v = _activeVoices[i];
                if (v.Stealing || v.Source == null || ReferenceEquals(v, _currentMusic)) continue;
                if (byClip ? !string.Equals(v.ClipId, clipId, System.StringComparison.Ordinal) : v.Channel != channel) continue;

                // A sound that has ended and only lets an echo ring out gives way first, whatever the mode.
                if (v.Finished)
                {
                    if (victim == null || !victim.Finished || v.VoiceId < victim.VoiceId)
                    {
                        victim = v;
                        victimDistance = float.MaxValue;
                    }
                    continue;
                }
                if (victim != null && victim.Finished) continue;

                if (mode == AudioVoiceSteal.StealOldest)
                {
                    if (victim == null || v.VoiceId < victim.VoiceId) victim = v;
                    continue;
                }
                float d = DistanceOf(v);
                if (d > victimDistance)
                {
                    victim = v;
                    victimDistance = d;
                }
            }

            if (victim == null) return false;
            // Farthest: a new sound that would be the farthest of all is the one to drop. At equal distance (all 2D sounds,
            // for instance) the oldest gives way, since the loop above keeps the first of equals.
            if (mode == AudioVoiceSteal.StealFarthest && !victim.Finished && victimDistance < newDistance) return false;

            victim.Stealing = true;
            victim.Outro = null; // no outro for a sound that is pushed out
            FadeOutAndReleaseAsync(victim, StealFadeSeconds, CancellationToken.None).Forget();
            return true;
        }

        /// <summary>
        /// Unity plays a limited number of real voices and silences the rest by AudioSource.priority (0 first, 256 last).
        /// Music and voice lines come first; 3D sounds get a lower priority the farther they are.
        /// </summary>
        private int PriorityFor(AudioChannel channel, AudioSource source)
        {
            switch (channel)
            {
                case AudioChannel.Music: return 0;
                case AudioChannel.Voice: return 16;
                case AudioChannel.Ui: return 24;
            }
            if (source.spatialBlend <= 0f) return 64;
            float range = Mathf.Max(1f, source.maxDistance);
            float distance = Vector3.Distance(source.transform.position, ListenerPosition());
            return 64 + Mathf.RoundToInt(Mathf.Clamp01(distance / range) * 191f);
        }

        private float DistanceOf(ActiveVoice voice)
        {
            var source = voice.Source;
            if (source == null || source.spatialBlend <= 0f) return 0f; // 2D sounds count as right at the listener
            return Vector3.Distance(source.transform.position, ListenerPosition());
        }

        private float DistanceOf(AudioPlayOptions opt)
        {
            bool is3D = opt.FollowTarget != null || opt.WorldPosition.HasValue || opt.SpatialBlend > 0f;
            if (!is3D) return 0f;
            Vector3 position = opt.FollowTarget != null ? opt.FollowTarget.position : (opt.WorldPosition ?? Vector3.zero);
            return Vector3.Distance(position, ListenerPosition());
        }

        private Vector3 ListenerPosition()
        {
            if (_listener == null && !_listenerPinned && Time.unscaledTime >= _nextListenerSearch)
            {
                _nextListenerSearch = Time.unscaledTime + ListenerSearchInterval;
                var found = Object.FindAnyObjectByType<AudioListener>();
                _listener = found != null ? found.transform : null;
            }
            return _listener != null ? _listener.position : Vector3.zero;
        }

        /// <summary>Keeps the priority of moving sounds up to date as they get closer or farther.</summary>
        private void RefreshPriority(ActiveVoice voice)
        {
            if (voice.Source != null && voice.Source.spatialBlend > 0f) voice.Source.priority = PriorityFor(voice.Channel, voice.Source);
        }
    }
}
