#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using GameCore.Audio;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.AudioTools
{
    /// <summary>
    /// Plays an AudioClip in the editor (Edit Mode or Play Mode) with volume, pitch and loop, through a hidden
    /// AudioSource that never shows up in the Hierarchy and is never saved. One clip (or one sequence) at a time.
    /// </summary>
    public static class AudioPreviewPlayer
    {
        private const double RepaintInterval = 0.033;
        private const double StartGrace = 0.15;

        private static readonly List<AudioClip> Queue = new List<AudioClip>();
        private static GameObject _host;
        private static AudioSource _source;
        private static bool _updateHooked;
        private static bool _lifetimeHooked;
        private static double _nextRepaint;
        private static double _startedAt;
        private static float _queueVolume;
        private static float _queuePitch;
        private static Func<AudioClip, AudioClipEdit> _queueEdits;

        // Running clip edit (null for a plain preview).
        private static AudioClipEdit _edit;
        private static float _baseVolume = 1f;
        private static float _basePitch = 1f;
        private static bool _loop;
        private static bool _firstPass;
        private static bool _waitingForDelay;
        private static double _delayUntil;
        private static double _tailUntil;
        private static float _lastTime;
        private static readonly float[] LevelBuffer = new float[1024];

        /// <summary>Called about 30 times per second while something plays, and once when playback stops. Use it to repaint.</summary>
        public static Action RepaintCallback;

        /// <summary>The clip being previewed, or null.</summary>
        public static AudioClip CurrentClip => _source != null && _updateHooked ? _source.clip : null;

        /// <summary>True while any preview is active (including the gaps between clips of a sequence).</summary>
        public static bool IsPlayingAny => CurrentClip != null;

        /// <summary>Playback position of the current clip as time / length, 0 when nothing plays.</summary>
        public static float Progress01
        {
            get
            {
                AudioClip clip = CurrentClip;
                if (clip == null || clip.length <= 0f) return 0f;
                return Mathf.Clamp01(_source.time / clip.length);
            }
        }

        /// <summary>Stops whatever is previewing and plays <paramref name="clip"/> as a 2D sound.</summary>
        public static void Play(AudioClip clip, float volume, float pitch, bool loop)
        {
            Queue.Clear();
            StartClip(clip, volume, pitch, loop);
        }

        /// <summary>
        /// Plays a clip with its trim, fades, delay, pan, automation and effects, like the game does. The edit is read every
        /// frame, so changes are heard while it plays. <paramref name="from"/> (seconds of the clip) skips the delay and
        /// starts there.
        /// </summary>
        public static void PlayEdited(AudioClip clip, AudioClipEdit edit, float volume, float pitch, bool loop, float from = -1f)
        {
            Queue.Clear();
            StartClip(clip, volume, pitch, loop, edit, from);
        }

        /// <summary>Playback position of the current clip in seconds, 0 when nothing plays.</summary>
        public static float CurrentTime => CurrentClip != null ? _source.time : 0f;

        /// <summary>Re-applies the effects of the running clip after its effect list changed.</summary>
        public static void RefreshEffects()
        {
            if (CurrentClip != null) ApplyEffects(_edit);
        }

        /// <summary>Linear peak and RMS of what one output channel (0 left, 1 right) plays right now.</summary>
        public static void GetLevels(int channel, out float peak, out float rms)
        {
            peak = 0f;
            rms = 0f;
            if (CurrentClip == null || _waitingForDelay || !_source.isPlaying) return;
            _source.GetOutputData(LevelBuffer, channel);
            float sum = 0f;
            for (int i = 0; i < LevelBuffer.Length; i++)
            {
                float sample = Mathf.Abs(LevelBuffer[i]);
                if (sample > peak) peak = sample;
                sum += sample * sample;
            }
            rms = Mathf.Sqrt(sum / LevelBuffer.Length);
        }

        /// <summary>
        /// Plays the clips one after another (null entries are skipped), never looping. <paramref name="edits"/> optionally
        /// returns the clip settings to apply.
        /// </summary>
        public static void PlaySequence(IList<AudioClip> clips, float volume, float pitch, Func<AudioClip, AudioClipEdit> edits = null)
        {
            Queue.Clear();
            _queueEdits = edits;
            if (clips != null)
            {
                for (int i = 0; i < clips.Count; i++)
                    if (clips[i] != null) Queue.Add(clips[i]);
            }

            if (Queue.Count == 0)
            {
                Stop();
                return;
            }

            _queueVolume = volume;
            _queuePitch = pitch;
            AudioClip first = Queue[0];
            Queue.RemoveAt(0);
            StartClip(first, volume, pitch, false, edits?.Invoke(first));
        }

        /// <summary>Stops the preview. Safe to call when nothing plays.</summary>
        public static void Stop()
        {
            Queue.Clear();
            _edit = null;
            _waitingForDelay = false;
            if (_source != null)
            {
                _source.Stop();
                _source.clip = null;
            }

            bool wasPlaying = _updateHooked;
            UnhookUpdate();
            if (wasPlaying) InvokeRepaint();
        }

        /// <summary>True when <paramref name="clip"/> is the clip currently previewing.</summary>
        public static bool IsPlaying(AudioClip clip)
        {
            return clip != null && CurrentClip == clip;
        }

        /// <summary>
        /// Turns looping of the running preview on or off without restarting it. Turned off, the current pass is the last.
        /// </summary>
        public static void SetLoop(bool loop)
        {
            if (CurrentClip == null || _loop == loop) return;
            _loop = loop;
            if (_edit == null)
            {
                _source.loop = loop;
                return;
            }
            _edit.GetRegion(_source.clip.length, out float start, out float end);
            _source.loop = loop && start <= 0f && end >= _source.clip.length;
            if (!_waitingForDelay && _tailUntil <= 0 && _source.isPlaying) ScheduleEnd(_source.time, end);
        }

        /// <summary>Changes the volume of the running preview (for live tweaking while a sound loops).</summary>
        public static void SetVolume(float volume)
        {
            _baseVolume = Mathf.Clamp01(volume);
            if (_source != null && _edit == null) _source.volume = _baseVolume;
        }

        /// <summary>Changes the pitch of the running preview.</summary>
        public static void SetPitch(float pitch)
        {
            _basePitch = SanitizePitch(pitch);
            if (_source != null && _edit == null) _source.pitch = _basePitch;
        }

        /// <summary>Stops the preview and destroys the hidden AudioSource. It is recreated on the next Play.</summary>
        public static void Dispose()
        {
            Stop();
            if (_host != null) UnityEngine.Object.DestroyImmediate(_host);
            _host = null;
            _source = null;

            if (_lifetimeHooked)
            {
                AssemblyReloadEvents.beforeAssemblyReload -= Dispose;
                EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
                _lifetimeHooked = false;
            }
        }

        private static void StartClip(AudioClip clip, float volume, float pitch, bool loop, AudioClipEdit edit = null, float from = -1f)
        {
            if (clip == null)
            {
                Stop();
                return;
            }

            EnsureSource();
            // Same clip still playing: seek it instead of Stop + Play. Unity applies a Stop late, so a position set right
            // before the next Play can be lost and a few samples from 0 s would be heard on top.
            bool reuse = edit != null && edit == _edit && _source.clip == clip && _source.isPlaying && _updateHooked &&
                         !_waitingForDelay && _tailUntil <= 0 && from >= 0f;
            if (!reuse)
            {
                _source.Stop();
                _source.clip = clip;
                _source.timeSamples = 0;
            }
            _edit = edit;
            _baseVolume = Mathf.Clamp01(volume);
            _basePitch = SanitizePitch(pitch);
            _loop = loop;
            _firstPass = true;
            _waitingForDelay = false;
            _tailUntil = 0;
            _source.volume = _baseVolume;
            _source.pitch = _basePitch;
            _source.panStereo = 0f;
            _source.loop = loop;
            ApplyEffects(edit);
            if (edit == null)
            {
                _source.time = from > 0f ? Mathf.Clamp(from, 0f, clip.length - 0.001f) : 0f;
                _source.Play();
            }
            else
            {
                edit.GetRegion(clip.length, out float start, out float end);
                bool seek = from >= 0f;
                _lastTime = seek && from < end ? Mathf.Max(start, from) : start;
                Seek(_lastTime);
                ApplyEdit(_lastTime);
                // The native loop wraps to the start of the file, not to the trimmed start.
                _source.loop = loop && start <= 0f && end >= clip.length;
                _waitingForDelay = !seek && edit.Delay > 0f;
                _delayUntil = EditorApplication.timeSinceStartup + edit.Delay;
                if (!_waitingForDelay)
                {
                    if (!reuse) _source.Play();
                    ScheduleEnd(_lastTime, end);
                }
            }
            _startedAt = EditorApplication.timeSinceStartup;

            if (!_updateHooked)
            {
                EditorApplication.update += OnUpdate;
                _updateHooked = true;
            }
            InvokeRepaint();
        }

        private static void ApplyEffects(AudioClipEdit edit)
        {
            bool needsFilters = edit != null && edit.NeedsFilters;
            _source.bypassEffects = !needsFilters;
            AudioFxRack.Apply(_host, needsFilters ? edit : null);
        }

        private static void Seek(float seconds)
        {
            AudioClip clip = _source.clip;
            _source.timeSamples = Mathf.Clamp(Mathf.RoundToInt(seconds * clip.frequency), 0, Mathf.Max(0, clip.samples - 1));
        }

        private static void ApplyEdit(float time)
        {
            _edit.GetRegion(_source.clip.length, out float start, out float end);
            float position = time - start, length = end - start;
            _source.volume = _baseVolume * _edit.EvaluateGain(position, length, _firstPass, !_loop);
            _source.pitch = Mathf.Clamp(_basePitch * _edit.EvaluatePitch(position, length), 0.05f, 3f);
            _source.panStereo = _edit.EvaluatePan(position, length);
        }

        /// <summary>Advances an edited preview. Returns false when the audible part has ended.</summary>
        private static bool TickEdit(double now)
        {
            if (_waitingForDelay)
            {
                if (now < _delayUntil) return true;
                _waitingForDelay = false;
                _startedAt = now;
                _source.Play();
                _edit.GetRegion(_source.clip.length, out float regionStart, out float regionEnd);
                ScheduleEnd(regionStart, regionEnd);
            }

            if (_tailUntil > 0) return now < _tailUntil;

            _edit.GetRegion(_source.clip.length, out float start, out float end);
            float time = _source.time;
            bool stopped = !_source.isPlaying && now - _startedAt > StartGrace;
            if (time >= end || stopped)
            {
                if (!_loop)
                {
                    // Let an echo or reverb ring out, as the game does.
                    float tail = AudioFxRack.GetTailSeconds(_edit.Effects);
                    if (tail <= 0f) return false;
                    _source.volume = 0f;
                    _source.loop = true;
                    if (!_source.isPlaying) _source.Play();
                    _source.SetScheduledEndTime(AudioSettings.dspTime + 1e9);
                    _tailUntil = now + tail;
                    return true;
                }
                time = start;
                Seek(start);
                if (!_source.isPlaying) _source.Play();
                _startedAt = now;
                _firstPass = false;
            }
            else if (time < start)
            {
                Seek(start); // wrapped by the native loop, or the start was dragged past the playhead
                time = start;
                _firstPass = false;
            }
            else if (time < _lastTime)
            {
                _firstPass = false;
            }

            _lastTime = time;
            ApplyEdit(time);
            ScheduleEnd(time, end);
            return true;
        }

        /// <summary>Lets the audio clock stop the clip at the end of the audible part, even when the editor updates late.</summary>
        private static void ScheduleEnd(float time, float end)
        {
            if (_source.loop || _source.pitch <= 0f) return;
            _source.SetScheduledEndTime(AudioSettings.dspTime + Mathf.Max(0f, end - time) / _source.pitch);
        }

        private static void EnsureSource()
        {
            if (_source != null) return;
            if (_host != null) UnityEngine.Object.DestroyImmediate(_host);

            _host = EditorUtility.CreateGameObjectWithHideFlags("GameCore Audio Preview", HideFlags.HideAndDontSave, typeof(AudioSource));
            _source = _host.GetComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.spatialBlend = 0f;
            _source.bypassEffects = true;
            _source.bypassListenerEffects = true;
            _source.bypassReverbZones = true;
            _source.ignoreListenerPause = true;
            _source.ignoreListenerVolume = true;

            if (!_lifetimeHooked)
            {
                AssemblyReloadEvents.beforeAssemblyReload += Dispose;
                EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
                _lifetimeHooked = true;
            }
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode || change == PlayModeStateChange.ExitingPlayMode)
                Stop();
        }

        private static void OnUpdate()
        {
            if (_source == null || _source.clip == null)
            {
                Stop();
                return;
            }

            double now = EditorApplication.timeSinceStartup;
            bool ended = _edit != null ? !TickEdit(now) : !_source.isPlaying && now - _startedAt > StartGrace;
            if (ended)
            {
                if (Queue.Count > 0)
                {
                    AudioClip next = Queue[0];
                    Queue.RemoveAt(0);
                    StartClip(next, _queueVolume, _queuePitch, false, _queueEdits?.Invoke(next));
                }
                else
                {
                    Stop();
                }
                return;
            }

            if (now >= _nextRepaint)
            {
                _nextRepaint = now + RepaintInterval;
                InvokeRepaint();
            }
        }

        private static void UnhookUpdate()
        {
            if (!_updateHooked) return;
            EditorApplication.update -= OnUpdate;
            _updateHooked = false;
        }

        private static void InvokeRepaint()
        {
            try
            {
                RepaintCallback?.Invoke();
            }
            catch (Exception)
            {
                // The window that asked for repaints is gone; stop calling it.
                RepaintCallback = null;
            }
        }

        private static float SanitizePitch(float pitch)
        {
            return pitch <= 0f ? 1f : Mathf.Clamp(pitch, 0.1f, 3f);
        }
    }
}
#endif
