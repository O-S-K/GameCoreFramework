#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using GameCore.Kernel;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// EventBus monitor: counts every event published while playing (per type, with a recent-events log),
    /// and lists all IEvent structs declared in the project so they are easy to find.
    /// </summary>
    public sealed class EventsDashboardTab : IGameCoreDashboardTab
    {
        private const int MaxLog = 200;

        private sealed class Counter
        {
            public Type Type;
            public int Count;
            public double LastTime;
        }

        private readonly Dictionary<Type, Counter> _counters = new Dictionary<Type, Counter>(64);
        private readonly List<Counter> _sorted = new List<Counter>(64);
        private readonly Queue<string> _log = new Queue<string>(MaxLog);
        private readonly List<Type> _declared = new List<Type>();
        private bool _recording = true;
        private bool _hooked;
        private int _total;
        private string _search = "";
        private Vector2 _countScroll;
        private Vector2 _logScroll;
        private Vector2 _declaredScroll;

        public string Id => "core.events";
        public string Title => "Events";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 33;
        public string BadgeText => Application.isPlaying && _total > 0 ? _total.ToString() : "";

        public void OnEnable()
        {
            _declared.Clear();
            foreach (Type type in TypeCache.GetTypesDerivedFrom<IEvent>())
            {
                if (type.IsValueType) _declared.Add(type);
            }
            _declared.Sort((a, b) => string.Compare(a.FullName, b.FullName, StringComparison.OrdinalIgnoreCase));

            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            Hook();
        }

        public void OnDisable()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            Unhook();
        }

        public void OnInspectorUpdate() { }

        private void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredPlayMode)
                Clear();
        }

        private void Hook()
        {
            if (_hooked) return;
            EventBus.OnGlobalEventPublished += OnPublished;
            _hooked = true;
        }

        private void Unhook()
        {
            if (!_hooked) return;
            EventBus.OnGlobalEventPublished -= OnPublished;
            _hooked = false;
        }

        private void OnPublished(Type type)
        {
            if (!_recording || type == null) return;

            if (!_counters.TryGetValue(type, out Counter counter))
            {
                counter = new Counter { Type = type };
                _counters[type] = counter;
                _sorted.Add(counter);
            }
            counter.Count++;
            counter.LastTime = EditorApplication.timeSinceStartup;
            _total++;

            if (_log.Count >= MaxLog) _log.Dequeue();
            _log.Enqueue("[" + Time.frameCount + "] " + type.Name);
        }

        private void Clear()
        {
            _counters.Clear();
            _sorted.Clear();
            _log.Clear();
            _total = 0;
        }

        public void OnGUI()
        {
            DrawLiveCard();
            DrawDeclaredCard();
        }

        private void DrawLiveCard()
        {
            GameCoreDashboardStyles.BeginCard("Published events",
                "Counts every EventBus.Publish while playing. An event published thousands of times per second is worth a look.");

            EditorGUILayout.BeginHorizontal();
            _recording = GUILayout.Toggle(_recording, _recording ? "Recording" : "Paused", EditorStyles.miniButton, GUILayout.Width(80f));
            if (GUILayout.Button("Clear", EditorStyles.miniButton, GUILayout.Width(50f)))
                Clear();
            GUILayout.FlexibleSpace();
            EditorGUILayout.LabelField(_total + " events, " + _sorted.Count + " types", GameCoreDashboardStyles.MutedLabel, GUILayout.Width(160f));
            EditorGUILayout.EndHorizontal();

            if (!Application.isPlaying && _total == 0)
            {
                EditorGUILayout.LabelField("Enter Play Mode to record events.", GameCoreDashboardStyles.MutedLabel);
                GameCoreDashboardStyles.EndCard();
                return;
            }

            _sorted.Sort((a, b) => b.Count.CompareTo(a.Count));
            double now = EditorApplication.timeSinceStartup;

            _countScroll = EditorGUILayout.BeginScrollView(_countScroll, GUILayout.MaxHeight(220f));
            for (int i = 0; i < _sorted.Count; i++)
            {
                Counter counter = _sorted[i];
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(counter.Type.Name, GUILayout.MinWidth(200f));
                EditorGUILayout.LabelField(counter.Count.ToString(), EditorStyles.boldLabel, GUILayout.Width(70f));
                double age = now - counter.LastTime;
                EditorGUILayout.LabelField(age < 1.0 ? "just now" : age.ToString("0") + " s ago", GameCoreDashboardStyles.MutedLabel, GUILayout.Width(80f));
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();

            EditorGUILayout.LabelField("Most recent (frame, type) — last " + MaxLog, EditorStyles.miniBoldLabel);
            _logScroll = EditorGUILayout.BeginScrollView(_logScroll, GUILayout.Height(120f));
            foreach (string line in _log)
                EditorGUILayout.LabelField(line, EditorStyles.miniLabel);
            EditorGUILayout.EndScrollView();

            GameCoreDashboardStyles.EndCard();
        }

        private void DrawDeclaredCard()
        {
            GameCoreDashboardStyles.BeginCard("Events declared in this project", _declared.Count + " structs implement IEvent.");
            _search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField);

            _declaredScroll = EditorGUILayout.BeginScrollView(_declaredScroll, GUILayout.MaxHeight(240f));
            for (int i = 0; i < _declared.Count; i++)
            {
                Type type = _declared[i];
                if (!string.IsNullOrEmpty(_search) &&
                    (type.FullName ?? type.Name).IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(type.Name, GUILayout.MinWidth(200f));
                EditorGUILayout.LabelField(type.Namespace ?? "", GameCoreDashboardStyles.MutedLabel, GUILayout.MinWidth(160f));
                EditorGUILayout.LabelField(type.Assembly.GetName().Name, GameCoreDashboardStyles.MutedLabel, GUILayout.MinWidth(120f));
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
            GameCoreDashboardStyles.EndCard();
        }

        [MenuItem("GameCore/Events/Event Monitor", false, 24)]
        private static void OpenTab() => GameCoreDashboardWindow.Open("core.events");
    }
}
#endif
