#if UNITY_EDITOR
using System;
using System.Collections.Generic;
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

        /// <summary>Plays the clips one after another (null entries are skipped), never looping.</summary>
        public static void PlaySequence(IList<AudioClip> clips, float volume, float pitch)
        {
            Queue.Clear();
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
            StartClip(first, volume, pitch, false);
        }

        /// <summary>Stops the preview. Safe to call when nothing plays.</summary>
        public static void Stop()
        {
            Queue.Clear();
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

        /// <summary>Changes the volume of the running preview (for live tweaking while a sound loops).</summary>
        public static void SetVolume(float volume)
        {
            if (_source != null) _source.volume = Mathf.Clamp01(volume);
        }

        /// <summary>Changes the pitch of the running preview.</summary>
        public static void SetPitch(float pitch)
        {
            if (_source != null) _source.pitch = SanitizePitch(pitch);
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

        private static void StartClip(AudioClip clip, float volume, float pitch, bool loop)
        {
            if (clip == null)
            {
                Stop();
                return;
            }

            EnsureSource();
            _source.Stop();
            _source.clip = clip;
            _source.volume = Mathf.Clamp01(volume);
            _source.pitch = SanitizePitch(pitch);
            _source.loop = loop;
            _source.time = 0f;
            _source.Play();
            _startedAt = EditorApplication.timeSinceStartup;

            if (!_updateHooked)
            {
                EditorApplication.update += OnUpdate;
                _updateHooked = true;
            }
            InvokeRepaint();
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
            if (!_source.isPlaying && now - _startedAt > StartGrace)
            {
                if (Queue.Count > 0)
                {
                    AudioClip next = Queue[0];
                    Queue.RemoveAt(0);
                    StartClip(next, _queueVolume, _queuePitch, false);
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
