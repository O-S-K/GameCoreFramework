#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using GameCore.Audio;
using GameCore.Editor.AudioTools;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace GameCore.Editor.Dashboard.Tabs
{
    public sealed partial class AudioEditorTab
    {
        private const float WaveHeight = 170f;
        private const float HandleZone = 18f;
        private const float MeterFloor = -60f;

        private static readonly Color FadeColor = new Color(0.25f, 0.85f, 0.30f);
        private static readonly Color TrimColor = new Color(0.33f, 0.55f, 0.98f);
        private static readonly string[] EffectNames = { "Low pass", "High pass", "Echo", "Reverb", "Chorus", "Distortion" };
        private static readonly int WaveControlHint = "GameCoreAudioWaveform".GetHashCode();

        private enum DragHandle { None, TrimStart, TrimEnd, FadeIn, FadeOut }

        // ---- view of the waveform, in seconds of the clip
        private float _viewStart, _viewEnd;
        private DragHandle _drag;
        private float _dragOffset; // from the handle to the pointer, so a handle does not jump when grabbed
        private Texture2D _waveTexture;
        private AudioClip _waveClip;
        private Vector4 _waveKey;

        // ---- levels
        private float _clipPeak, _clipRms;
        private readonly float[] _peakHold = new float[2];
        private double _lastMeterTime;

        private void ResetView()
        {
            _viewStart = 0f;
            _viewEnd = _clip != null ? _clip.length : 1f;
            _drag = DragHandle.None;
        }

        private void MeasureClip()
        {
            _clipPeak = 0f;
            _clipRms = float.NaN;
            if (_clip == null) return;
            _clipPeak = AudioWaveform.Get(_clip).Peak;
            float[] samples = (long)_clip.samples * _clip.channels <= 20000000L ? AudioClipProcessor.ReadLoadedSamples(_clip) : null;
            if (samples == null) return;
            double sum = 0.0;
            for (int i = 0; i < samples.Length; i++) sum += samples[i] * (double)samples[i];
            _clipRms = (float)Math.Sqrt(sum / samples.Length);
        }

        private void ReleaseWaveformTexture()
        {
            if (_waveTexture != null) Object.DestroyImmediate(_waveTexture);
            _waveTexture = null;
            _waveClip = null;
        }

        private float TimeToX(float time, float width) => (time - _viewStart) / Mathf.Max(0.0001f, _viewEnd - _viewStart) * width;
        private float XToTime(float x, float width) => _viewStart + x / Mathf.Max(1f, width) * (_viewEnd - _viewStart);

        // ================================================================ clip editor

        private void DrawClipEditor()
        {
            if (_entry == null) return;
            if (_clip == null)
            {
                GUILayout.Space(20f);
                GUILayout.Label(_keyMode
                    ? "Pick the clip this Addressables key loads (above) to edit its settings on the waveform."
                    : "Select a clip above to edit its trim, fades, pan, pitch, effects and automation.", GameCoreEditorUI.EmptyState);
                return;
            }

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(_clip.name, EditorStyles.boldLabel, GUILayout.MinWidth(60f));
            GUILayout.Label(_clip.length.ToString("0.00", CultureInfo.InvariantCulture) + " s, " + _clip.channels + " ch, " + _clip.frequency + " Hz", GameCoreEditorUI.RowLabelMuted, GUILayout.Height(18f));
            GUILayout.FlexibleSpace();
            using (new EditorGUI.DisabledScope(_viewStart <= 0f && _viewEnd >= _clip.length))
                if (GUILayout.Button(new GUIContent("Fit", "Show the whole clip. Ctrl + wheel zooms, Shift + wheel scrolls."), EditorStyles.miniButton, GUILayout.Width(36f))) ResetView();
            if (GUILayout.Button(new GUIContent("Copy", "Copy these clip settings"), EditorStyles.miniButton, GUILayout.Width(46f))) _clipboard = _edit.Clone();
            using (new EditorGUI.DisabledScope(_clipboard == null))
                if (GUILayout.Button(new GUIContent("Paste", "Paste the copied settings onto this clip"), EditorStyles.miniButton, GUILayout.Width(46f)))
                    Defer(() => // may add effect and lane rows: not in the middle of this event's layout
                    {
                        BeginEdit("Paste Clip Settings");
                        _edit.CopySettingsFrom(_clipboard);
                        AudioPreviewPlayer.RefreshEffects();
                    });
            using (new EditorGUI.DisabledScope(_edit.IsDefault))
                if (GUILayout.Button(new GUIContent("Reset", "Back to the plain clip"), EditorStyles.miniButton, GUILayout.Width(46f)))
                {
                    BeginEdit("Reset Clip Settings");
                    _edit.CopySettingsFrom(new AudioClipEdit());
                    AudioPreviewPlayer.RefreshEffects();
                }
            GUILayout.Space(6f);
            DrawSaveButton(EditorStyles.miniButton);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            Rect wave = GUILayoutUtility.GetRect(100f, WaveHeight, GUILayout.ExpandWidth(true));
            DrawWaveform(new Rect(wave.x + 6f, wave.y, Mathf.Max(10f, wave.width - 12f), wave.height));
            DrawMeter(GUILayoutUtility.GetRect(92f, WaveHeight, GUILayout.Width(92f)));
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(4f);

            DrawClipFields();
            GUILayout.Space(6f);

            if (GameCoreEditorUI.PaneWidth >= 720f)
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.BeginVertical(EditorStyles.helpBox, GUILayout.Width(GameCoreEditorUI.PaneWidth * 0.5f - 8f));
                DrawEffects();
                EditorGUILayout.EndVertical();
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                DrawAutomation();
                EditorGUILayout.EndVertical();
                EditorGUILayout.EndHorizontal();
            }
            else
            {
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                DrawEffects();
                EditorGUILayout.EndVertical();
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                DrawAutomation();
                EditorGUILayout.EndVertical();
            }
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            DrawBake();
            EditorGUILayout.EndVertical();
        }

        private void DrawClipFields()
        {
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 56f;

            EditorGUILayout.BeginHorizontal();
            EditField("Volume", "Volume of this clip, multiplied with the sound's own volume", _edit.Volume, 0f, 1f, (e, v) => e.Volume = v);
            EditField("Boost", "Extra loudness in dB above volume 1, up to +12. Uses an audio filter: not on WebGL, and loud clips may clip. Not shown on the meter.", _edit.BoostDb, 0f, 12f, (e, v) => e.BoostDb = v);
            EditField("Pan", "-1 left, 1 right. 2D sounds only.", _edit.Pan, -1f, 1f, (e, v) => e.Pan = v);
            EditField("Pitch", "Multiplied with the sound's own pitch", _edit.Pitch > 0f ? _edit.Pitch : 1f, 0.1f, 3f, (e, v) => e.Pitch = v);
            EditorGUILayout.EndHorizontal();

            _edit.GetRegion(_clip.length, out float start, out float end);
            EditorGUILayout.BeginHorizontal();
            SecondsField("Start", "Seconds cut off the beginning", _edit.TrimStart, v => SetHandle(DragHandle.TrimStart, v));
            SecondsField("End", "Seconds cut off the end", _edit.TrimEnd, v => SetHandle(DragHandle.TrimEnd, _clip.length - v));
            SecondsField("Fade in", "Seconds. On a looping sound only the first pass fades in.", _edit.FadeIn, v => SetHandle(DragHandle.FadeIn, start + v));
            SecondsField("Fade out", "Seconds. Ignored while the sound loops.", _edit.FadeOut, v => SetHandle(DragHandle.FadeOut, end - v));
            SecondsField("Delay", "Silence before the clip starts, in seconds", _edit.Delay, v =>
            {
                BeginEdit("Change Clip Delay");
                _edit.Delay = v;
            });
            EditorGUILayout.EndHorizontal();
            GUILayout.Label("Audible part: " + start.ToString("0.000", CultureInfo.InvariantCulture) + " to " + end.ToString("0.000", CultureInfo.InvariantCulture) + " s (" + (end - start).ToString("0.000", CultureInfo.InvariantCulture) + " s)", GameCoreEditorUI.WrapMini);
            EditorGUIUtility.labelWidth = labelWidth;
        }

        private void EditField(string label, string tooltip, float value, float min, float max, Action<AudioClipEdit, float> set)
        {
            EditorGUI.BeginChangeCheck();
            float changed = EditorGUILayout.Slider(new GUIContent(label, tooltip), value, min, max, GUILayout.MinWidth(60f));
            if (!EditorGUI.EndChangeCheck()) return;
            BeginEdit("Change Clip " + label);
            set(_edit, changed);
        }

        private void SecondsField(string label, string tooltip, float value, Action<float> set)
        {
            EditorGUI.BeginChangeCheck();
            float changed = EditorGUILayout.FloatField(new GUIContent(label, tooltip), Mathf.Round(value * 1000f) / 1000f, GUILayout.MinWidth(60f));
            if (EditorGUI.EndChangeCheck()) set(Mathf.Max(0f, changed));
        }

        /// <summary>Moves a trim or fade to a position given in seconds of the clip, keeping everything inside the audible part.</summary>
        private void SetHandle(DragHandle handle, float time)
        {
            BeginEdit("Edit Clip " + handle);
            MoveHandle(_edit, _clip.length, (int)handle, time);
        }

        /// <summary>
        /// Moves a trim or fade (1 start, 2 end, 3 fade in, 4 fade out) to <paramref name="time"/> seconds of the clip. Fades
        /// are shortened when the audible part gets too short for them and never overlap each other.
        /// </summary>
        public static void MoveHandle(AudioClipEdit edit, float clipLength, int handle, float time)
        {
            edit.GetRegion(clipLength, out float start, out float end);
            time = Mathf.Clamp(time, 0f, clipLength);
            switch ((DragHandle)handle)
            {
                case DragHandle.TrimStart:
                    start = Mathf.Clamp(time, 0f, Mathf.Max(0f, end - AudioClipEdit.MinRegionSeconds));
                    edit.TrimStart = start;
                    break;
                case DragHandle.TrimEnd:
                    end = Mathf.Clamp(time, Mathf.Min(clipLength, start + AudioClipEdit.MinRegionSeconds), clipLength);
                    edit.TrimEnd = clipLength - end;
                    break;
                case DragHandle.FadeIn:
                    edit.FadeIn = Mathf.Clamp(time - start, 0f, Mathf.Max(0f, end - start - edit.FadeOut));
                    break;
                case DragHandle.FadeOut:
                    edit.FadeOut = Mathf.Clamp(end - time, 0f, Mathf.Max(0f, end - start - edit.FadeIn));
                    break;
            }
            edit.FadeIn = Mathf.Min(edit.FadeIn, end - start);
            edit.FadeOut = Mathf.Min(edit.FadeOut, end - start - edit.FadeIn);
        }

        // ================================================================ waveform

        private void DrawWaveform(Rect rect)
        {
            int control = GUIUtility.GetControlID(WaveControlHint, FocusType.Passive, rect);
            _edit.GetRegion(_clip.length, out float start, out float end);
            HandleWaveformInput(rect, control, start, end);
            if (Event.current.type != EventType.Repaint) return;

            EditorGUI.DrawRect(rect, new Color(0.13f, 0.13f, 0.13f));
            GUI.BeginClip(rect);
            float width = rect.width, height = rect.height;
            GUI.DrawTexture(new Rect(0f, 0f, width, height), WaveTexture(rect), ScaleMode.StretchToFill);
            DrawTimeRuler(width, height);

            float x0 = TimeToX(start, width), x1 = TimeToX(end, width);
            var cut = new Color(0.08f, 0.08f, 0.08f, 0.72f);
            if (x0 > 0f) EditorGUI.DrawRect(new Rect(0f, 0f, Mathf.Min(x0, width), height), cut);
            if (x1 < width) EditorGUI.DrawRect(new Rect(Mathf.Max(0f, x1), 0f, width - Mathf.Max(0f, x1), height), cut);
            DrawEnvelope(start, end, width, height);

            EditorGUI.DrawRect(new Rect(x0, 0f, 1f, height), TrimColor);
            EditorGUI.DrawRect(new Rect(x1 - 1f, 0f, 1f, height), TrimColor);
            Triangle(x0, height, TrimColor, _drag == DragHandle.TrimStart);
            Triangle(x1, height, TrimColor, _drag == DragHandle.TrimEnd);
            float fadeInX = TimeToX(start + _edit.FadeIn, width), fadeOutX = TimeToX(end - _edit.FadeOut, width);
            FadeFlag(fadeInX, true, _drag == DragHandle.FadeIn);
            FadeFlag(fadeOutX, false, _drag == DragHandle.FadeOut);

            if (IsPlaying(_clip)) EditorGUI.DrawRect(new Rect(TimeToX(AudioPreviewPlayer.CurrentTime, width), 0f, 1.5f, height), Color.white);
            if (_drag != DragHandle.None) DrawDragLabel(start, end, width);
            GUI.EndClip();
        }

        private Texture2D WaveTexture(Rect rect)
        {
            float scale = EditorGUIUtility.pixelsPerPoint;
            var key = new Vector4(Mathf.Round(rect.width * scale), Mathf.Round(rect.height * scale), _viewStart, _viewEnd);
            if (_waveTexture != null && _waveClip == _clip && _waveKey == key) return _waveTexture;
            ReleaseWaveformTexture();
            _waveTexture = AudioWaveform.Get(_clip).Render((int)key.x, (int)key.y, _viewStart / _clip.length, _viewEnd / _clip.length, WaveColor, true);
            _waveClip = _clip;
            _waveKey = key;
            return _waveTexture;
        }

        /// <summary>The volume over time (clip volume x fades x volume lanes), with the faded parts filled.</summary>
        private void DrawEnvelope(float start, float end, float width, float height)
        {
            float regionLength = end - start;
            int from = Mathf.Max(0, Mathf.FloorToInt(TimeToX(start, width)));
            int to = Mathf.Min(Mathf.CeilToInt(width), Mathf.CeilToInt(TimeToX(end, width)));
            if (to <= from) return;
            var fill = new Color(FadeColor.r, FadeColor.g, FadeColor.b, 0.16f);
            var points = new List<Vector3>((to - from) / 2 + 2);
            for (int x = from; ; x = Mathf.Min(to, x + 2))
            {
                float position = Mathf.Clamp(XToTime(x, width) - start, 0f, regionLength);
                float y = 1f + (1f - _edit.EvaluateGain(position, regionLength)) * (height - 2f);
                points.Add(new Vector3(x, y));
                bool fading = position < _edit.FadeIn || position > regionLength - _edit.FadeOut;
                if (fading && x < to) EditorGUI.DrawRect(new Rect(x, y, Mathf.Min(2, to - x), height - y), fill);
                if (x >= to) break;
            }
            Color previous = Handles.color;
            Handles.color = FadeColor;
            Handles.DrawAAPolyLine(2f, points.ToArray());
            Handles.color = previous;
        }

        private void DrawTimeRuler(float width, float height)
        {
            float span = _viewEnd - _viewStart;
            float step = NiceStep(span / Mathf.Max(1f, width / 80f));
            string format = step >= 1f ? "0" : step >= 0.1f ? "0.0" : step >= 0.01f ? "0.00" : "0.000";
            for (float time = Mathf.Ceil(_viewStart / step) * step; time <= _viewEnd; time += step)
            {
                float x = TimeToX(time, width);
                EditorGUI.DrawRect(new Rect(x, 0f, 1f, height), new Color(1f, 1f, 1f, 0.06f));
                GUI.Label(new Rect(x + 2f, height * 0.5f - 7f, 60f, 14f), time.ToString(format, CultureInfo.InvariantCulture) + "s", TinyTime);
            }
        }

        private static float NiceStep(float raw)
        {
            raw = Mathf.Max(0.001f, raw);
            float power = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(raw)));
            float fraction = raw / power;
            return power * (fraction <= 1f ? 1f : fraction <= 2f ? 2f : fraction <= 5f ? 5f : 10f);
        }

        private static void Triangle(float x, float bottom, Color color, bool active)
        {
            Color previous = Handles.color;
            Handles.color = active ? Color.Lerp(color, Color.white, 0.4f) : color;
            Handles.DrawAAConvexPolygon(new Vector3(x, bottom - 13f), new Vector3(x - 8f, bottom), new Vector3(x + 8f, bottom));
            Handles.color = previous;
        }

        private static void FadeFlag(float x, bool fadeIn, bool active)
        {
            Color previous = Handles.color;
            Handles.color = active ? Color.Lerp(FadeColor, Color.white, 0.4f) : FadeColor;
            float side = fadeIn ? 1f : -1f;
            Handles.DrawAAConvexPolygon(new Vector3(x, 1f), new Vector3(x + side * 13f, 1f), new Vector3(x + side * 13f, 8f), new Vector3(x, 14f));
            Handles.color = previous;
        }

        private void DrawDragLabel(float start, float end, float width)
        {
            float time;
            string text;
            switch (_drag)
            {
                case DragHandle.TrimStart: time = start; text = "start " + start.ToString("0.000", CultureInfo.InvariantCulture) + " s"; break;
                case DragHandle.TrimEnd: time = end; text = "end " + end.ToString("0.000", CultureInfo.InvariantCulture) + " s"; break;
                case DragHandle.FadeIn: time = start + _edit.FadeIn; text = "fade in " + _edit.FadeIn.ToString("0.000", CultureInfo.InvariantCulture) + " s"; break;
                default: time = end - _edit.FadeOut; text = "fade out " + _edit.FadeOut.ToString("0.000", CultureInfo.InvariantCulture) + " s"; break;
            }
            var label = new Rect(Mathf.Clamp(TimeToX(time, width) + 10f, 0f, width - 100f), 18f, 100f, 16f);
            EditorGUI.DrawRect(label, new Color(0f, 0f, 0f, 0.75f));
            GUI.Label(label, text, TinyTime);
        }

        private void HandleWaveformInput(Rect rect, int control, float start, float end)
        {
            Event e = Event.current;
            float width = rect.width;
            var top = new Rect(rect.x - 6f, rect.y, width + 12f, HandleZone);
            var bottom = new Rect(rect.x - 6f, rect.yMax - HandleZone, width + 12f, HandleZone);
            EditorGUIUtility.AddCursorRect(top, MouseCursor.SlideArrow);
            EditorGUIUtility.AddCursorRect(bottom, MouseCursor.SlideArrow);
            Vector2 mouse = e.mousePosition;
            float localX = mouse.x - rect.x;

            switch (e.GetTypeForControl(control))
            {
                case EventType.MouseDown when e.button == 0 && (rect.Contains(mouse) || top.Contains(mouse) || bottom.Contains(mouse)):
                    _drag = DragHandle.None;
                    if (top.Contains(mouse))
                        _drag = Nearest(localX, TimeToX(start + _edit.FadeIn, width) + 6f, DragHandle.FadeIn, TimeToX(end - _edit.FadeOut, width) - 6f, DragHandle.FadeOut);
                    else if (bottom.Contains(mouse))
                        _drag = Nearest(localX, TimeToX(start, width), DragHandle.TrimStart, TimeToX(end, width), DragHandle.TrimEnd);
                    GUIUtility.keyboardControl = 0;
                    if (_drag == DragHandle.None) Play(_clip, Mathf.Max(0f, XToTime(localX, width)));
                    else if (e.clickCount == 2)
                    {
                        // Double click puts the handle back.
                        SetHandle(_drag, _drag == DragHandle.TrimStart ? 0f : _drag == DragHandle.TrimEnd ? _clip.length : _drag == DragHandle.FadeIn ? start : end);
                        _drag = DragHandle.None;
                    }
                    else
                    {
                        float handleTime = _drag == DragHandle.TrimStart ? start : _drag == DragHandle.TrimEnd ? end
                            : _drag == DragHandle.FadeIn ? start + _edit.FadeIn : end - _edit.FadeOut;
                        _dragOffset = localX - TimeToX(handleTime, width);
                        GUIUtility.hotControl = control;
                    }
                    e.Use();
                    break;

                case EventType.MouseDrag when GUIUtility.hotControl == control:
                    if (_drag != DragHandle.None) SetHandle(_drag, XToTime(localX - _dragOffset, width));
                    e.Use();
                    break;

                case EventType.MouseUp when GUIUtility.hotControl == control:
                    GUIUtility.hotControl = 0;
                    _drag = DragHandle.None;
                    e.Use();
                    break;

                case EventType.ScrollWheel when rect.Contains(mouse) && (e.control || e.command || e.shift):
                    // With Shift some systems report the wheel on the x axis.
                    float wheel = Mathf.Abs(e.delta.y) > Mathf.Abs(e.delta.x) ? e.delta.y : e.delta.x;
                    if (e.shift) ScrollView(wheel);
                    else ZoomView(XToTime(localX, width), wheel);
                    e.Use();
                    break;
            }
        }

        private static DragHandle Nearest(float x, float xa, DragHandle a, float xb, DragHandle b)
        {
            float da = Mathf.Abs(x - xa), db = Mathf.Abs(x - xb);
            if (Mathf.Min(da, db) > 14f) return DragHandle.None;
            return da <= db ? a : b;
        }

        private void ZoomView(float around, float wheel)
        {
            float span = _viewEnd - _viewStart;
            float newSpan = Mathf.Clamp(span * Mathf.Pow(1.12f, wheel), Mathf.Min(0.02f, _clip.length), _clip.length);
            _viewStart = Mathf.Clamp(around - (around - _viewStart) * newSpan / span, 0f, _clip.length - newSpan);
            _viewEnd = _viewStart + newSpan;
        }

        private void ScrollView(float wheel)
        {
            float span = _viewEnd - _viewStart;
            _viewStart = Mathf.Clamp(_viewStart + wheel * span * 0.04f, 0f, _clip.length - span);
            _viewEnd = _viewStart + span;
        }

        // ================================================================ meter

        private static float ToDb(float linear) => linear > 0.00001f ? 20f * Mathf.Log10(linear) : -100f;
        private static string DbText(float linear) => linear > 0.00001f ? ToDb(linear).ToString("0.0", CultureInfo.InvariantCulture) + " dB" : "-∞ dB";

        private void DrawMeter(Rect rect)
        {
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(rect, GameCoreEditorUI.PanelBg);
            AudioPreviewPlayer.GetLevels(0, out float leftPeak, out float leftRms);
            AudioPreviewPlayer.GetLevels(1, out float rightPeak, out float rightRms);

            double now = EditorApplication.timeSinceStartup;
            float decay = Mathf.Pow(0.2f, Mathf.Clamp01((float)(now - _lastMeterTime)));
            _lastMeterTime = now;
            _peakHold[0] = Mathf.Max(leftPeak, _peakHold[0] * decay);
            _peakHold[1] = Mathf.Max(rightPeak, _peakHold[1] * decay);
            bool playing = AudioPreviewPlayer.IsPlayingAny;
            if (!playing) _peakHold[0] = _peakHold[1] = 0f;

            var bars = new Rect(rect.x + 8f, rect.y + 8f, rect.width - 16f, rect.height - 48f);
            DrawMeterBar(new Rect(bars.x, bars.y, 12f, bars.height), leftRms, _peakHold[0]);
            DrawMeterBar(new Rect(bars.x + 15f, bars.y, 12f, bars.height), rightRms, _peakHold[1]);
            for (int db = 0; db >= (int)MeterFloor; db -= 12)
            {
                float y = bars.y + bars.height * (db / MeterFloor);
                GUI.Label(new Rect(bars.x + 34f, y - 7f, 40f, 14f), db.ToString(), TinyTime);
            }

            GUI.Label(rect, new GUIContent("", "While playing: the level after volume, fades and pan, before effects. Stopped: the plain clip."));

            // While playing: the output. Otherwise: the clip itself.
            float peak = playing ? Mathf.Max(leftPeak, rightPeak) : _clipPeak;
            float rms = playing ? Mathf.Max(leftRms, rightRms) : _clipRms;
            GUI.Label(new Rect(rect.x + 4f, rect.yMax - 34f, rect.width - 4f, 15f), "Peak " + DbText(peak), EditorStyles.miniLabel);
            GUI.Label(new Rect(rect.x + 4f, rect.yMax - 19f, rect.width - 4f, 15f), "RMS " + (float.IsNaN(rms) ? "(play)" : DbText(rms)), EditorStyles.miniLabel);
        }

        private static void DrawMeterBar(Rect rect, float rms, float peak)
        {
            EditorGUI.DrawRect(rect, new Color(0.08f, 0.08f, 0.08f));
            float level = Mathf.Clamp01(1f - ToDb(rms) / MeterFloor);
            float[] limits = { 0f, 0.7f, 0.9f, 1f }; // green to -18 dB, yellow to -6 dB, red above
            Color[] colors = { new Color(0.27f, 0.72f, 0.36f), new Color(0.92f, 0.80f, 0.22f), new Color(0.86f, 0.25f, 0.22f) };
            for (int i = 0; i < colors.Length; i++)
            {
                float upper = Mathf.Min(level, limits[i + 1]);
                if (upper <= limits[i]) break;
                EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - rect.height * upper, rect.width, rect.height * (upper - limits[i])), colors[i]);
            }
            float hold = Mathf.Clamp01(1f - ToDb(peak) / MeterFloor);
            if (hold > 0f) EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - rect.height * hold, rect.width, 2f), peak >= 0.99f ? colors[2] : Color.white);
        }

        // ================================================================ effects

        private void DrawEffects()
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("FX rack", "Unity's built-in filters. One effect of each type is heard. Not available on WebGL."), EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(new GUIContent("＋ Add effect", "Add an effect to this clip"), EditorStyles.miniButton)) ShowEffectMenu();
            EditorGUILayout.EndHorizontal();

            int count = _edit.Effects != null ? _edit.Effects.Count : 0;
            if (count == 0) GUILayout.Label("No effects.", GameCoreEditorUI.WrapMini);
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 86f;
            for (int i = 0; i < count; i++)
            {
                AudioFx fx = _edit.Effects[i];
                if (fx == null) continue;
                int index = i;
                EditorGUILayout.BeginHorizontal();
                EditorGUI.BeginChangeCheck();
                bool enabled = EditorGUILayout.ToggleLeft(EffectNames[(int)fx.Type], fx.Enabled, EditorStyles.boldLabel);
                if (EditorGUI.EndChangeCheck()) ChangeEffect(() => fx.Enabled = enabled);
                if (GUILayout.Button(new GUIContent("−", "Remove this effect"), EditorStyles.miniButton, GUILayout.Width(22f)))
                    Defer(() => ChangeEffect(() => _edit.Effects.RemoveAt(index)));
                EditorGUILayout.EndHorizontal();

                using (new EditorGUI.DisabledScope(!fx.Enabled))
                {
                    if (fx.Type == AudioFxType.Reverb)
                    {
                        EditorGUI.BeginChangeCheck();
                        var preset = (AudioReverbPreset)EditorGUILayout.EnumPopup("Preset", AudioFxRack.ToPreset(fx.A));
                        if (EditorGUI.EndChangeCheck()) ChangeEffect(() => fx.A = (float)preset);
                        continue;
                    }
                    AudioFxParameter[] parameters = AudioFxRack.GetParameters(fx.Type);
                    if (parameters.Length > 0) EffectSlider(parameters[0], fx.A, v => fx.A = v);
                    if (parameters.Length > 1) EffectSlider(parameters[1], fx.B, v => fx.B = v);
                    if (parameters.Length > 2) EffectSlider(parameters[2], fx.C, v => fx.C = v);
                }
            }
            EditorGUIUtility.labelWidth = labelWidth;
        }

        private void EffectSlider(AudioFxParameter parameter, float value, Action<float> set)
        {
            EditorGUI.BeginChangeCheck();
            float changed = EditorGUILayout.Slider(parameter.Name, value, parameter.Min, parameter.Max);
            if (EditorGUI.EndChangeCheck()) ChangeEffect(() => set(changed));
        }

        private void ChangeEffect(Action change)
        {
            BeginEdit("Change Clip Effects");
            change();
            AudioPreviewPlayer.RefreshEffects();
        }

        private void ShowEffectMenu()
        {
            var menu = new GenericMenu();
            for (int i = 0; i < EffectNames.Length; i++)
            {
                var type = (AudioFxType)i;
                bool used = _edit.Effects != null && _edit.Effects.Exists(fx => fx != null && fx.Type == type);
                if (used) menu.AddDisabledItem(new GUIContent(EffectNames[i]), true);
                else menu.AddItem(new GUIContent(EffectNames[i]), false, () => ChangeEffect(() =>
                {
                    if (_edit.Effects == null) _edit.Effects = new List<AudioFx>();
                    _edit.Effects.Add(AudioFx.Create(type));
                }));
            }
            menu.ShowAsContext();
        }

        // ================================================================ automation

        private void DrawAutomation()
        {
            EditorGUILayout.BeginHorizontal();
            int count = _edit.Automation != null ? _edit.Automation.Count : 0;
            GUILayout.Label(new GUIContent("Automation", "Curves over the audible part, from its start (left) to its end (right)"), EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            if (count > 0 && GUILayout.Button(_showAutomation ? "Hide lanes" : "Show " + count + " lane" + (count == 1 ? "" : "s"), EditorStyles.miniButton))
            {
                _showAutomation = !_showAutomation;
                GUIUtility.ExitGUI();
            }
            if (GUILayout.Button("＋ Add lane", EditorStyles.miniButton))
            {
                var menu = new GenericMenu();
                foreach (AudioAutomationTarget target in Enum.GetValues(typeof(AudioAutomationTarget)))
                    menu.AddItem(new GUIContent(target.ToString()), false, () => AddLane(target));
                menu.ShowAsContext();
            }
            EditorGUILayout.EndHorizontal();

            if (count == 0)
            {
                GUILayout.Label("No lanes. A lane changes volume, pan or pitch while the clip plays.", GameCoreEditorUI.WrapMini);
                return;
            }
            if (!_showAutomation) return;

            for (int i = 0; i < count; i++)
            {
                AudioAutomationLane lane = _edit.Automation[i];
                if (lane == null) continue;
                int index = i;
                EditorGUILayout.BeginHorizontal();
                EditorGUI.BeginChangeCheck();
                bool enabled = EditorGUILayout.ToggleLeft(lane.Target.ToString(), lane.Enabled, GUILayout.Width(74f));
                if (EditorGUI.EndChangeCheck())
                {
                    BeginEdit("Toggle Automation Lane");
                    lane.Enabled = enabled;
                }

                Rect range = LaneRange(lane.Target);
                EditorGUI.BeginChangeCheck();
                // A copy: the field edits curves in place, which would bypass Undo.
                var copy = new AnimationCurve(lane.Curve != null ? lane.Curve.keys : Array.Empty<Keyframe>());
                AnimationCurve curve = EditorGUILayout.CurveField(copy, LaneColor(lane.Target), range, GUILayout.Height(34f), GUILayout.MinWidth(60f));
                if (EditorGUI.EndChangeCheck())
                {
                    BeginEdit("Edit Automation Curve");
                    lane.Curve = curve;
                }
                GUILayout.Label(range.yMax.ToString("0.#", CultureInfo.InvariantCulture) + "\n" + range.yMin.ToString("0.#", CultureInfo.InvariantCulture), EditorStyles.miniLabel, GUILayout.Width(22f));
                if (GUILayout.Button(new GUIContent("−", "Remove this lane"), EditorStyles.miniButton, GUILayout.Width(22f)))
                    Defer(() =>
                    {
                        BeginEdit("Remove Automation Lane");
                        _edit.Automation.RemoveAt(index);
                    });
                EditorGUILayout.EndHorizontal();
            }
        }

        private void AddLane(AudioAutomationTarget target)
        {
            BeginEdit("Add Automation Lane");
            if (_edit.Automation == null) _edit.Automation = new List<AudioAutomationLane>();
            float neutral = target == AudioAutomationTarget.Pan ? 0f : 1f;
            _edit.Automation.Add(new AudioAutomationLane { Target = target, Curve = AnimationCurve.Linear(0f, neutral, 1f, neutral) });
            _showAutomation = true;
            GameCoreEditorUI.Repaint();
        }

        private static Rect LaneRange(AudioAutomationTarget target)
        {
            switch (target)
            {
                case AudioAutomationTarget.Pan: return new Rect(0f, -1f, 1f, 2f);
                case AudioAutomationTarget.Pitch: return new Rect(0f, 0f, 1f, 3f);
                default: return new Rect(0f, 0f, 1f, 1f);
            }
        }

        private static Color LaneColor(AudioAutomationTarget target)
        {
            switch (target)
            {
                case AudioAutomationTarget.Pan: return TrimColor;
                case AudioAutomationTarget.Pitch: return WaveColor;
                default: return FadeColor;
            }
        }

        // ================================================================ bake

        private void DrawBake()
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("Save as new clip", EditorStyles.boldLabel, GUILayout.Width(120f));
            _bake.Normalize = GUILayout.Toggle(_bake.Normalize, new GUIContent("Normalize", "Raise or lower the result so its peak is at -1 dB"), GUILayout.Width(84f));
            _bake.Reverse = GUILayout.Toggle(_bake.Reverse, new GUIContent("Reverse", "Only in the saved file; the preview plays forwards"), GUILayout.Width(70f));
            _bake.Mono = GUILayout.Toggle(_bake.Mono, new GUIContent("Mono", "Mix all channels into one"), GUILayout.Width(56f));
            GUILayout.FlexibleSpace();
            bool changes = _edit.ChangesPlayback || _bake.Normalize || _bake.Reverse || _bake.Mono;
            using (new EditorGUI.DisabledScope(!changes))
                if (GUILayout.Button(new GUIContent("Save as .wav…", changes ? "Render trim, fades, volume, boost, pan, pitch, delay and automation into a new file. Effects are not rendered." : "Nothing to render: the clip has no changes."), GUILayout.Width(110f)))
                    Defer(BakeClip);
            EditorGUILayout.EndHorizontal();
        }

        private static GUIStyle _tinyTime;

        private static GUIStyle TinyTime => _tinyTime ??= new GUIStyle(EditorStyles.miniLabel)
        {
            fontSize = 9,
            padding = new RectOffset(2, 0, 0, 0),
            normal = { textColor = new Color(0.78f, 0.78f, 0.78f) }
        };
    }
}
#endif
