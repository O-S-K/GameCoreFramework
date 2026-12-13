#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.Pooling;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// Pool manager. "Live monitor" shows every pool while playing (fill, peak, memory, history, test spawn, prewarm tuning);
    /// "Catalog" edits PoolCatalogSO assets in a table (inline editing, multi-select, drag and drop, validation).
    /// </summary>
    public sealed class PoolDashboardTab : IGameCoreDashboardTab, IGameCoreFillTab
    {
        private const string Prefs = "GameCore.Pool.";
        private const int HistorySize = 120;
        private const float ScrollbarWidth = 13f;
        private const float ThumbWidth = 46f;
        private const float SparkWidth = 104f;

        /// <summary>Sort orders of the live table.</summary>
        public enum LiveSort { Name = 0, MostActive = 1, HighestPeak = 2, MostMemory = 3, FillPercent = 4 }

        private static readonly string[] SortNames = { "Name", "Most active", "Highest peak", "Most memory", "Fill %" };

        private sealed class History
        {
            public readonly float[] Samples = new float[HistorySize];
            public int Count;
            public int Head;
            public int FirstTotal = -1;
        }

        // ---- shared state
        private int _mode; // 0 = live monitor, 1 = catalog
        private string _search = "";
        private string _status = "";
        private MessageType _statusType = MessageType.None;
        private double _nextSceneLookup;
        private PoolCatalogSO _sceneCatalog;
        private UnityEngine.Object _sceneOwner;

        // ---- live monitor
        private readonly SplitState _liveSplit = new SplitState(220f) { MinLeft = 150f, MinRight = 300f };
        private readonly List<PoolDebugEntry> _entries = new List<PoolDebugEntry>(64);
        private readonly List<PoolDebugEntry> _frozen = new List<PoolDebugEntry>(64);
        private readonly List<PoolDebugEntry> _view = new List<PoolDebugEntry>(64);
        private readonly List<string> _liveGroups = new List<string>();
        private readonly Dictionary<(string, string), History> _history = new Dictionary<(string, string), History>();
        private readonly Comparison<PoolDebugEntry> _liveComparison;
        private PrefabPoolService _service;
        private string _serviceProblem = "";
        private LiveSort _sort = LiveSort.Name;
        private bool _sortInvert;
        private bool _compact;
        private bool _live = true;
        private bool _onlyGrowing;
        private string _liveGroup; // null = all groups
        private (string, string) _selectedPool;
        private Vector2 _liveScroll;
        private Vector2 _liveSideScroll;

        // ---- catalog
        private readonly SplitState _catalogSplit = new SplitState(190f) { MinLeft = 140f, MinRight = 320f };
        private readonly List<PoolCatalogSO> _catalogs = new List<PoolCatalogSO>();
        private string[] _catalogNames = new string[0];
        private PoolCatalogSO _catalog;
        private readonly List<int> _rows = new List<int>();
        private readonly HashSet<int> _selection = new HashSet<int>();
        private readonly List<string> _problems = new List<string>();
        private readonly List<string> _catalogGroups = new List<string>();
        private readonly Dictionary<string, int> _groupCounts = new Dictionary<string, int>();
        private string[] _entryProblems = new string[0];
        private bool _rowsDirty = true;
        private int _anchorRow = -1;
        private string _catalogGroup; // null = all groups
        private bool _onlyProblems;
        private int _sortColumn = -1;
        private bool _sortAscending = true;
        private bool _scrollToEnd;
        private Vector2 _catalogScroll;
        private Vector2 _catalogSideScroll;
        private int _seenVersion;

        private static int s_catalogVersion;
        private static readonly Dictionary<GameObject, long> s_memory = new Dictionary<GameObject, long>();
        private static readonly Vector3[] s_sparkPoints = new Vector3[HistorySize];
        private static FieldInfo s_instanceMapField;
        private static GUIStyle s_boldRow;
        private static GUIStyle s_iconButton;

        public string Id => "core.pool";
        public string Title => "Pools";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 31;

        public string BadgeText
        {
            get
            {
                if (_problems.Count > 0) return "WARN " + _problems.Count;
                if (Application.isPlaying && _service != null && _service.ActiveInstanceCount > 0)
                    return _service.ActiveInstanceCount.ToString();
                return "";
            }
        }

        public PoolDashboardTab()
        {
            _liveComparison = CompareLive;
        }

        private static GUIStyle BoldRow => s_boldRow ??= new GUIStyle(GameCoreEditorUI.RowLabel) { fontStyle = FontStyle.Bold };
        private static GUIStyle IconButton => s_iconButton ??= new GUIStyle(EditorStyles.miniButton) { padding = new RectOffset(0, 0, 0, 0), alignment = TextAnchor.MiddleCenter };

        // ================================================================ lifecycle

        public void OnEnable()
        {
            _compact = EditorPrefs.GetBool(Prefs + "Compact", false);
            _onlyGrowing = EditorPrefs.GetBool(Prefs + "OnlyGrowing", false);
            _sort = (LiveSort)Mathf.Clamp(EditorPrefs.GetInt(Prefs + "Sort", 0), 0, SortNames.Length - 1);
            _liveSplit.LeftWidth = EditorPrefs.GetFloat(Prefs + "LiveSplit", 220f);
            _catalogSplit.LeftWidth = EditorPrefs.GetFloat(Prefs + "CatalogSplit", 190f);
            _mode = Application.isPlaying ? 0 : 1;

            RefreshCatalogList();
            _sceneCatalog = FindSceneCatalog(out _sceneOwner);
            string guid = EditorPrefs.GetString(Prefs + "CatalogGuid", "");
            PoolCatalogSO saved = string.IsNullOrEmpty(guid) ? null : AssetDatabase.LoadAssetAtPath<PoolCatalogSO>(AssetDatabase.GUIDToAssetPath(guid));
            _catalog = saved != null ? saved : (_sceneCatalog != null ? _sceneCatalog : (_catalogs.Count > 0 ? _catalogs[0] : null));
            _seenVersion = s_catalogVersion;
            Validate();

            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorApplication.projectChanged += OnProjectChanged;
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        public void OnDisable()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.projectChanged -= OnProjectChanged;
            Undo.undoRedoPerformed -= OnUndoRedo;
            SavePrefs();
            _service = null;
            _entries.Clear();
            _frozen.Clear();
            _view.Clear();
            _history.Clear();
        }

        public void OnInspectorUpdate()
        {
            Sample();
        }

        private void SavePrefs()
        {
            EditorPrefs.SetBool(Prefs + "Compact", _compact);
            EditorPrefs.SetBool(Prefs + "OnlyGrowing", _onlyGrowing);
            EditorPrefs.SetInt(Prefs + "Sort", (int)_sort);
            EditorPrefs.SetFloat(Prefs + "LiveSplit", _liveSplit.LeftWidth);
            EditorPrefs.SetFloat(Prefs + "CatalogSplit", _catalogSplit.LeftWidth);
        }

        private void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredPlayMode)
            {
                _mode = 0;
                _live = true;
                _history.Clear();
                s_memory.Clear();
            }
            else if (change == PlayModeStateChange.EnteredEditMode)
            {
                _mode = 1;
                _service = null;
                _entries.Clear();
                _frozen.Clear();
                _rowsDirty = true;
            }
            _nextSceneLookup = 0;
            GameCoreEditorUI.Repaint();
        }

        private void OnProjectChanged()
        {
            RefreshCatalogList();
            _rowsDirty = true;
            Validate();
            GameCoreEditorUI.Repaint();
        }

        private void OnUndoRedo()
        {
            _selection.Clear();
            _rowsDirty = true;
            Validate();
            GameCoreEditorUI.Repaint();
        }

        private void SetStatus(string text, MessageType type = MessageType.None)
        {
            _status = text ?? "";
            _statusType = type;
            GameCoreEditorUI.Repaint();
        }

        // ================================================================ GUI root

        public void OnGUI()
        {
            if (Event.current.type == EventType.Layout)
                PrepareFrame();

            DrawModeToolbar();
            if (_mode == 0)
            {
                DrawLiveToolbar();
                DrawLive();
            }
            else
            {
                DrawCatalogToolbar();
                DrawCatalog();
            }
            DrawStatusBar();
        }

        /// <summary>Everything that decides which controls exist is updated here, during Layout only.</summary>
        private void PrepareFrame()
        {
            UpdateService();
            if (EditorApplication.timeSinceStartup >= _nextSceneLookup)
            {
                _nextSceneLookup = EditorApplication.timeSinceStartup + 1.0;
                _sceneCatalog = FindSceneCatalog(out _sceneOwner);
                if (_sceneCatalog == null && _service != null) _sceneCatalog = ReadServiceCatalog(_service);
            }

            if (_seenVersion != s_catalogVersion)
            {
                _seenVersion = s_catalogVersion;
                _rowsDirty = true;
                Validate();
            }

            if (_mode == 0)
            {
                BuildLiveView();
            }
            else if (_catalog != null)
            {
                for (int i = 0; i < _rows.Count && !_rowsDirty; i++)
                    if (_rows[i] >= _catalog.Entries.Count || _catalog.Entries[_rows[i]] == null) _rowsDirty = true;
                if (_entryProblems.Length != _catalog.Entries.Count) Validate();
                if (_rowsDirty) RebuildRows();
            }
        }

        private void DrawModeToolbar()
        {
            GameCoreEditorUI.BeginToolbar();
            bool live = GameCoreEditorUI.ToolbarToggle(_mode == 0, "Live monitor", 92f, "Pools of the running game (Play Mode)");
            bool catalog = GameCoreEditorUI.ToolbarToggle(_mode == 1, "Catalog", 64f, "Edit the PoolCatalogSO assets that are prewarmed at boot");
            int wanted = _mode;
            if (live && _mode != 0) wanted = 0;
            else if (catalog && _mode != 1) wanted = 1;
            GUILayout.Space(6f);
            string search = GameCoreEditorUI.SearchField(_search, 100f);
            if (search != _search)
            {
                _search = search;
                _rowsDirty = true;
            }
            GameCoreEditorUI.EndToolbar();

            if (wanted != _mode)
            {
                _mode = wanted;
                _rowsDirty = true;
                GameCoreEditorUI.Repaint();
                GUIUtility.ExitGUI();
            }
        }

        private void DrawStatusBar()
        {
            string left = _status;
            MessageType type = _statusType;
            string right;
            if (_mode == 0)
            {
                List<PoolDebugEntry> source = Source;
                int active = 0, total = 0;
                long memory = 0;
                for (int i = 0; i < source.Count; i++)
                {
                    active += source[i].ActiveCount;
                    total += source[i].TotalCount;
                    memory += EstimateInstanceMemory(source[i].Prefab) * source[i].TotalCount;
                }
                right = _service == null ? "" : source.Count + " pools · " + active + " active / " + total + " instances · ~" + GameCoreEditorUI.FormatSize(memory);
            }
            else
            {
                if (string.IsNullOrEmpty(left) && _problems.Count > 0)
                {
                    left = _problems[0] + (_problems.Count > 1 ? "  (+" + (_problems.Count - 1) + " more)" : "");
                    type = MessageType.Warning;
                }
                right = "";
                if (_catalog != null)
                {
                    int instances = 0;
                    long memory = 0;
                    for (int i = 0; i < _catalog.Entries.Count; i++)
                    {
                        PoolCatalogEntry entry = _catalog.Entries[i];
                        if (entry == null) continue;
                        int prewarm = Mathf.Max(0, entry.PrewarmCount);
                        instances += prewarm;
                        memory += EstimateInstanceMemory(entry.Prefab) * prewarm;
                    }
                    right = _catalog.Entries.Count + " pools · " + instances + " instances created at boot · ~" + GameCoreEditorUI.FormatSize(memory) + " prewarm";
                }
            }
            GameCoreEditorUI.StatusBar(left, right, type);
        }

        private static void PaintRow(Rect rect, int index, bool selected)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (selected) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowSelected);
            else if (rect.Contains(Event.current.mousePosition)) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowHover);
            else if ((index & 1) == 1) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowZebra);
        }

        private static bool MiniButton(Rect rect, string text, string tooltip = null)
        {
            return GUI.Button(new Rect(rect.x + 1f, rect.y + 2f, rect.width - 2f, rect.height - 4f), new GUIContent(text, tooltip), EditorStyles.miniButton);
        }

        // ================================================================ live: data

        private List<PoolDebugEntry> Source => _live ? _entries : _frozen;

        private void UpdateService()
        {
            _service = null;
            if (!Application.isPlaying)
            {
                _serviceProblem = "Enter Play Mode to monitor live pools.\nSwitch to \"Catalog\" to edit what is prewarmed at boot.";
                return;
            }

            ServiceContainer root = GameCoreContext.RootContainer;
            if (root == null)
            {
                _serviceProblem = "GameCore has not booted yet.\nAdd a GameCoreRoot to the scene (GameCore > Quick Setup Scene) and enter Play Mode again.";
                return;
            }

            IPrefabPoolService found = null;
            try { root.TryResolve<IPrefabPoolService>(out found); }
            catch (Exception) { found = null; }
            if (found == null)
            {
                _serviceProblem = "The Pooling module is not installed.\nEnable \"Pooling\" on GameCoreRoot or add a PoolingInstallerBehaviour to the scene.";
                return;
            }

            _service = found as PrefabPoolService;
            if (_service == null)
                _serviceProblem = "IPrefabPoolService is implemented by " + found.GetType().Name + ".\nThe live monitor needs GameCore's PrefabPoolService debug API.";
        }

        private bool Fetch()
        {
            if (_service == null) return false;
            try
            {
                _service.GetDebugEntries(_entries);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void Sample()
        {
            UpdateService();
            if (_service == null)
            {
                if (!Application.isPlaying && _entries.Count > 0)
                {
                    _entries.Clear();
                    _frozen.Clear();
                }
                return;
            }

            if (!Fetch()) return;
            for (int i = 0; i < _entries.Count; i++)
            {
                PoolDebugEntry e = _entries[i];
                History h = GetHistory(e, true);
                if (h.FirstTotal < 0) h.FirstTotal = e.TotalCount;
                h.Samples[h.Head] = e.ActiveCount;
                h.Head = (h.Head + 1) % HistorySize;
                if (h.Count < HistorySize) h.Count++;
            }
        }

        private History GetHistory(PoolDebugEntry e, bool create)
        {
            var key = (e.Group ?? "", e.Name ?? "");
            if (!_history.TryGetValue(key, out History h) && create)
            {
                h = new History();
                _history[key] = h;
            }
            return h;
        }

        private void BuildLiveView()
        {
            List<PoolDebugEntry> source = Source;
            _view.Clear();
            _liveGroups.Clear();
            for (int i = 0; i < source.Count; i++)
            {
                PoolDebugEntry e = source[i];
                string group = e.Group ?? "Default";
                if (!_liveGroups.Contains(group)) _liveGroups.Add(group);
                if (_liveGroup != null && group != _liveGroup) continue;
                if (!GameCoreEditorUI.Matches(e.Name, _search)) continue;
                if (_onlyGrowing && !IsGrowing(e)) continue;
                _view.Add(e);
            }
            _liveGroups.Sort(StringComparer.OrdinalIgnoreCase);
            if (_liveGroup != null && !_liveGroups.Contains(_liveGroup) && source.Count > 0) _liveGroup = null;
            _view.Sort(_liveComparison);
        }

        private bool IsGrowing(PoolDebugEntry e)
        {
            PoolCatalogEntry entry = FindCatalogEntry(_sceneCatalog, e.Name, e.Prefab);
            if (entry != null && e.PeakActiveCount > entry.PrewarmCount) return true;
            History h = GetHistory(e, false);
            return h != null && h.FirstTotal >= 0 && e.TotalCount > h.FirstTotal;
        }

        private static float FillOf(PoolDebugEntry e) => e.TotalCount > 0 ? (float)e.ActiveCount / e.TotalCount : 0f;

        private int CompareLive(PoolDebugEntry a, PoolDebugEntry b)
        {
            int c;
            switch (_sort)
            {
                case LiveSort.MostActive: c = b.ActiveCount.CompareTo(a.ActiveCount); break;
                case LiveSort.HighestPeak: c = b.PeakActiveCount.CompareTo(a.PeakActiveCount); break;
                case LiveSort.MostMemory:
                    c = (EstimateInstanceMemory(b.Prefab) * b.TotalCount).CompareTo(EstimateInstanceMemory(a.Prefab) * a.TotalCount);
                    break;
                case LiveSort.FillPercent: c = FillOf(b).CompareTo(FillOf(a)); break;
                default: c = 0; break;
            }
            if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return _sortInvert ? -c : c;
        }

        private void SetSort(LiveSort sort)
        {
            if (_sort == sort) _sortInvert = !_sortInvert;
            else
            {
                _sort = sort;
                _sortInvert = false;
            }
            SavePrefs();
        }

        // ================================================================ live: static logic

        /// <summary>Rounds <paramref name="value"/> up to the next multiple of <paramref name="multiple"/> (values at or below 0 give 0).</summary>
        public static int RoundUpToMultiple(int value, int multiple)
        {
            if (value <= 0 || multiple <= 0) return Mathf.Max(0, value);
            return (value + multiple - 1) / multiple * multiple;
        }

        /// <summary>
        /// Prewarm count worth writing to the catalog: the peak rounded up to a multiple of 4 when the pool had to grow
        /// (peak above prewarm) or when less than half of the prewarmed instances were ever used. Returns
        /// <paramref name="prewarm"/> unchanged when there is nothing to suggest (including a pool that was never used).
        /// </summary>
        public static int SuggestPrewarm(int prewarm, int peak)
        {
            if (peak <= 0) return prewarm;
            int rounded = RoundUpToMultiple(peak, 4);
            if (peak > prewarm) return rounded;
            if (rounded * 2 <= prewarm) return rounded;
            return prewarm;
        }

        /// <summary>"prewarm 5 → peak 37: raise prewarm", "prewarm 200 → peak 12: lower prewarm", or "" when the size fits.</summary>
        public static string BuildTuningHint(int prewarm, int peak)
        {
            int suggested = SuggestPrewarm(prewarm, peak);
            if (suggested > prewarm) return "prewarm " + prewarm + " → peak " + peak + ": raise prewarm";
            if (suggested < prewarm) return "prewarm " + prewarm + " → peak " + peak + ": lower prewarm";
            return "";
        }

        /// <summary>Catalog entry for a live pool: matched by key first (AssetKey equals the pool name), then by prefab. Null when not in the catalog.</summary>
        public static PoolCatalogEntry FindCatalogEntry(PoolCatalogSO catalog, string poolName, GameObject prefab)
        {
            if (catalog == null || catalog.Entries == null) return null;
            PoolCatalogEntry byPrefab = null;
            for (int i = 0; i < catalog.Entries.Count; i++)
            {
                PoolCatalogEntry entry = catalog.Entries[i];
                if (entry == null) continue;
                if (!string.IsNullOrEmpty(poolName) && string.Equals(entry.AssetKey, poolName, StringComparison.Ordinal)) return entry;
                if (byPrefab == null && prefab != null && entry.Prefab == prefab) byPrefab = entry;
            }
            return byPrefab;
        }

        /// <summary>
        /// Rough runtime size of one instance: the prefab's GameObject plus all of its components (children included),
        /// measured with Profiler.GetRuntimeMemorySizeLong. Shared assets (meshes, textures, materials) are not counted. Cached per prefab.
        /// </summary>
        public static long EstimateInstanceMemory(GameObject prefab)
        {
            if (prefab == null) return 0;
            if (s_memory.TryGetValue(prefab, out long cached)) return cached;
            long size = 0;
            try
            {
                size = UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(prefab);
                Component[] components = prefab.GetComponentsInChildren<Component>(true);
                for (int i = 0; i < components.Length; i++)
                    if (components[i] != null) size += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(components[i]);
            }
            catch (Exception)
            {
                size = 0;
            }
            s_memory[prefab] = size;
            return size;
        }

        /// <summary>
        /// CSV of a pool table with the header "name,group,active,inactive,total,peak,max,memory". Memory is in bytes
        /// (<paramref name="instanceMemory"/> per instance × total; 0 when the callback is null). Values with commas or quotes are quoted.
        /// </summary>
        public static string BuildCsv(IReadOnlyList<PoolDebugEntry> entries, Func<GameObject, long> instanceMemory = null)
        {
            var sb = new StringBuilder(256);
            sb.Append("name,group,active,inactive,total,peak,max,memory\n");
            if (entries == null) return sb.ToString();
            for (int i = 0; i < entries.Count; i++)
            {
                PoolDebugEntry e = entries[i];
                long memory = instanceMemory != null ? instanceMemory(e.Prefab) * e.TotalCount : 0;
                sb.Append(CsvCell(e.Name)).Append(',').Append(CsvCell(e.Group)).Append(',')
                    .Append(e.ActiveCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(e.InactiveCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(e.TotalCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(e.PeakActiveCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(e.MaxCapacity.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(memory.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }
            return sb.ToString();
        }

        private static string CsvCell(string value)
        {
            value = value ?? "";
            if (value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>Where "Spawn test" puts an instance: 5 units in front of the last active Scene view camera, else Camera.main, else the origin.</summary>
        public static Vector3 GetTestSpawnPosition()
        {
            Camera camera = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.camera : null;
            if (camera == null) camera = Camera.main;
            return camera != null ? camera.transform.position + camera.transform.forward * 5f : Vector3.zero;
        }

        /// <summary>The pool catalog the open scene boots with (GameCoreRoot first, then PoolingInstallerBehaviour) and the component that holds it.</summary>
        public static PoolCatalogSO FindSceneCatalog(out UnityEngine.Object owner)
        {
            owner = null;
            try
            {
                GameCoreRoot root = UnityEngine.Object.FindFirstObjectByType<GameCoreRoot>(FindObjectsInactive.Include);
                if (root != null)
                {
                    owner = root;
                    return root.PoolCatalog;
                }

                PoolingInstallerBehaviour installer = UnityEngine.Object.FindFirstObjectByType<PoolingInstallerBehaviour>(FindObjectsInactive.Include);
                if (installer != null)
                {
                    owner = installer;
                    using (var so = new SerializedObject(installer))
                    {
                        SerializedProperty property = so.FindProperty("_poolCatalog");
                        return property != null ? property.objectReferenceValue as PoolCatalogSO : null;
                    }
                }
            }
            catch (Exception)
            {
                // Scene lookup is best effort.
            }
            return null;
        }

        private static PoolCatalogSO ReadServiceCatalog(PrefabPoolService service)
        {
            try
            {
                FieldInfo field = typeof(PrefabPoolService).GetField("_catalog", BindingFlags.Instance | BindingFlags.NonPublic);
                return field != null ? field.GetValue(service) as PoolCatalogSO : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ================================================================ live: actions

        private void SpawnTest(PoolDebugEntry e)
        {
            if (_service == null || e.Prefab == null) return;
            Vector3 position = GetTestSpawnPosition();
            GameObject instance = null;
            try
            {
                // Pools registered by prefab are spawned by prefab; key-only pools (Addressables) must be spawned by key,
                // otherwise the service would open a second pool for the same prefab.
                if (_service.TryGetStats(e.Prefab, out _)) instance = _service.Spawn(e.Prefab, position);
                else if (_service.TryGetStats(e.Name, out _)) instance = _service.Spawn(e.Name, position);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }

            if (instance != null)
            {
                Selection.activeGameObject = instance;
                SetStatus("Spawned '" + e.Name + "' at " + position.ToString("0.0") + " (selected in the Hierarchy).");
            }
            else
            {
                SetStatus("'" + e.Name + "' did not spawn (pool is at its max size with limit mode ReturnNull, or the pool is gone).", MessageType.Warning);
            }
            Fetch();
        }

        private void PrewarmMore(PoolDebugEntry e, int count)
        {
            if (_service == null || e.Prefab == null) return;
            int before = e.TotalCount;
            try
            {
                if (_service.TryGetStats(e.Prefab, out _)) _service.Prewarm(e.Prefab, count, e.Group, e.MaxCapacity);
                else if (_service.TryGetStats(e.Name, out _)) _service.PrewarmAsync(e.Name, count, e.Group, e.MaxCapacity).Forget();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }

            Fetch();
            int after = before;
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i].Name == e.Name && _entries[i].Group == e.Group) after = _entries[i].TotalCount;
            int added = after - before;
            if (added >= count) SetStatus("Prewarmed " + added + " more '" + e.Name + "' (" + after + " total).");
            else SetStatus("Prewarmed " + added + " of " + count + " '" + e.Name + "': the pool reached its max size " + e.MaxCapacity + ".", MessageType.Warning);
        }

        /// <summary>Selects the active instances of a pool. Reads the service's private instance map by reflection.</summary>
        private void SelectActive(PoolDebugEntry e)
        {
            if (_service == null) return;
            var found = new List<UnityEngine.Object>();
            try
            {
                if (s_instanceMapField == null)
                    s_instanceMapField = typeof(PrefabPoolService).GetField("_instanceToBucket", BindingFlags.Instance | BindingFlags.NonPublic);
                if (s_instanceMapField != null && s_instanceMapField.GetValue(_service) is IDictionary map)
                {
                    FieldInfo prefabField = null, groupField = null;
                    foreach (DictionaryEntry pair in map)
                    {
                        object bucket = pair.Value;
                        if (bucket == null) continue;
                        if (prefabField == null)
                        {
                            prefabField = bucket.GetType().GetField("Prefab");
                            groupField = bucket.GetType().GetField("Group");
                            if (prefabField == null || groupField == null) break;
                        }
                        var prefab = prefabField.GetValue(bucket) as GameObject;
                        var group = groupField.GetValue(bucket) as string;
                        if (prefab == e.Prefab && group == e.Group && pair.Key is GameObject instance && instance != null)
                            found.Add(instance);
                    }
                }
                else
                {
                    SetStatus("Cannot read the active instances of this PrefabPoolService version.", MessageType.Warning);
                    return;
                }
            }
            catch (Exception ex)
            {
                SetStatus("Cannot read active instances: " + ex.Message, MessageType.Warning);
                return;
            }

            Selection.objects = found.ToArray();
            SetStatus(found.Count == 0 ? "'" + e.Name + "' has no active instance." : "Selected " + found.Count + " active '" + e.Name + "' in the Hierarchy.");
        }

        private bool TryGetSuggestion(PoolDebugEntry e, out PoolCatalogEntry entry, out int suggested)
        {
            entry = FindCatalogEntry(_sceneCatalog, e.Name, e.Prefab);
            suggested = 0;
            if (entry == null) return false;
            suggested = SuggestPrewarm(entry.PrewarmCount, e.PeakActiveCount);
            if (entry.MaxSize > 0) suggested = Mathf.Min(suggested, entry.MaxSize);
            return suggested != entry.PrewarmCount;
        }

        private void ApplySuggestion(PoolDebugEntry e)
        {
            if (!TryGetSuggestion(e, out PoolCatalogEntry entry, out int suggested)) return;
            int before = entry.PrewarmCount;
            Undo.RecordObject(_sceneCatalog, "Apply peak as prewarm");
            entry.PrewarmCount = suggested;
            EditorUtility.SetDirty(_sceneCatalog);
            s_catalogVersion++;
            SetStatus("'" + e.Name + "': prewarm " + before + " → " + suggested + " written to " + _sceneCatalog.name + " (takes effect at the next boot).");
        }

        private void ApplyAllSuggestions()
        {
            List<PoolDebugEntry> source = Source;
            var changes = new List<(PoolCatalogEntry entry, int value)>();
            var text = new StringBuilder();
            for (int i = 0; i < source.Count; i++)
            {
                if (!TryGetSuggestion(source[i], out PoolCatalogEntry entry, out int suggested)) continue;
                bool duplicate = false;
                for (int k = 0; k < changes.Count; k++) duplicate |= ReferenceEquals(changes[k].entry, entry);
                if (duplicate) continue;
                changes.Add((entry, suggested));
                if (changes.Count <= 20)
                    text.Append(source[i].Name).Append(": ").Append(entry.PrewarmCount).Append(" → ").Append(suggested)
                        .Append("  (peak ").Append(source[i].PeakActiveCount).Append(")\n");
            }

            if (changes.Count == 0)
            {
                EditorUtility.DisplayDialog("Apply all suggestions",
                    _sceneCatalog == null
                        ? "No pool catalog was found for the running scene, so there is nothing to write to."
                        : "Every catalog pool already has a fitting prewarm count for the peaks seen so far.", "OK");
                return;
            }

            if (changes.Count > 20) text.Append("… and ").Append(changes.Count - 20).Append(" more\n");
            if (!EditorUtility.DisplayDialog("Apply all suggestions",
                    "Write these prewarm counts to " + _sceneCatalog.name + "? The current values are replaced (Undo restores them).\n\n" + text,
                    "Apply " + changes.Count, "Cancel"))
                return;

            Undo.RecordObject(_sceneCatalog, "Apply prewarm suggestions");
            for (int i = 0; i < changes.Count; i++) changes[i].entry.PrewarmCount = changes[i].value;
            EditorUtility.SetDirty(_sceneCatalog);
            s_catalogVersion++;
            SetStatus("Applied " + changes.Count + " prewarm suggestions to " + _sceneCatalog.name + ".");
        }

        private void ExportCsv()
        {
            string path = EditorUtility.SaveFilePanel("Export pool table", "", "pools.csv", "csv");
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                File.WriteAllText(path, BuildCsv(_view, EstimateInstanceMemory));
                SetStatus("Exported " + _view.Count + " pools to " + path);
            }
            catch (Exception ex)
            {
                SetStatus("Export failed: " + ex.Message, MessageType.Error);
            }
        }

        private void CollectGarbage()
        {
            long before = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong();
            GC.Collect();
            long after = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong();
            SetStatus("GC.Collect: managed heap " + GameCoreEditorUI.FormatSize(before) + " → " + GameCoreEditorUI.FormatSize(after) + ".");
        }

        // ================================================================ live: GUI

        private void DrawLiveToolbar()
        {
            bool wide = GameCoreEditorUI.PaneWidth >= 780f;
            GameCoreEditorUI.BeginToolbar();
            EditorGUI.BeginChangeCheck();
            GUILayout.Label("Sort", EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            _sort = (LiveSort)EditorGUILayout.Popup((int)_sort, SortNames, EditorStyles.toolbarPopup, GUILayout.Width(100f));
            _compact = GameCoreEditorUI.ToolbarToggle(_compact, "Compact", 0f, "One line per pool, no thumbnails");
            _onlyGrowing = GameCoreEditorUI.ToolbarToggle(_onlyGrowing, "Only growing", 0f,
                "Pools whose peak exceeded the catalog prewarm count, or whose total grew since Play started");
            if (EditorGUI.EndChangeCheck()) SavePrefs();

            bool live = GameCoreEditorUI.ToolbarToggle(_live, "Live", 0f, "Off: the table shows a frozen snapshot");
            bool refresh = !_live && GameCoreEditorUI.ToolbarButton("Refresh", 0f, "Take a new snapshot");
            GUILayout.FlexibleSpace();

            using (new EditorGUI.DisabledScope(_service == null))
            {
                if (wide)
                {
                    if (GameCoreEditorUI.ToolbarButton("GC Collect", 0f, "Run System.GC.Collect()")) CollectGarbage();
                    if (GameCoreEditorUI.ToolbarButton("Apply all suggestions…", 0f, "Write every suggested prewarm count to the scene's pool catalog"))
                    {
                        ApplyAllSuggestions();
                        GUIUtility.ExitGUI();
                    }
                    if (GameCoreEditorUI.ToolbarButton("Export CSV…", 0f, "Save the current table as CSV"))
                    {
                        ExportCsv();
                        GUIUtility.ExitGUI();
                    }
                }
                else if (EditorGUILayout.DropdownButton(new GUIContent("More"), FocusType.Passive, EditorStyles.toolbarDropDown, GUILayout.Width(54f)))
                {
                    var menu = new GenericMenu();
                    menu.AddItem(new GUIContent("GC Collect"), false, CollectGarbage);
                    menu.AddItem(new GUIContent("Apply all suggestions…"), false, ApplyAllSuggestions);
                    menu.AddItem(new GUIContent("Export CSV…"), false, ExportCsv);
                    menu.ShowAsContext();
                }
            }
            GameCoreEditorUI.EndToolbar();

            if (refresh)
            {
                Fetch();
                _frozen.Clear();
                _frozen.AddRange(_entries);
                SetStatus("Snapshot taken at " + DateTime.Now.ToString("HH:mm:ss") + ".");
            }
            if (live != _live)
            {
                _live = live;
                _frozen.Clear();
                _frozen.AddRange(_entries);
                GameCoreEditorUI.Repaint();
                GUIUtility.ExitGUI();
            }
        }

        private void DrawLive()
        {
            if (_service == null)
            {
                GameCoreEditorUI.EmptyStateFill(_serviceProblem);
                return;
            }

            List<PoolDebugEntry> source = Source;
            float paneWidth = GameCoreEditorUI.PaneWidth;
            GameCoreEditorUI.BeginSplit(_liveSplit, paneWidth);
            DrawLiveSidebar(source);
            GameCoreEditorUI.SplitDivider(_liveSplit);

            float width = paneWidth - _liveSplit.LeftWidth - 1f;
            DrawGroupStrip(source);
            DrawLiveHeader(width);
            _liveScroll = EditorGUILayout.BeginScrollView(_liveScroll, GUILayout.ExpandHeight(true));
            if (_view.Count == 0)
            {
                GUILayout.Label(source.Count == 0
                        ? "No pools yet.\nA pool appears when a catalog entry is prewarmed or a prefab is spawned through Core.Pool."
                        : "No pool matches the current search and filters.",
                    GameCoreEditorUI.EmptyState);
            }
            for (int i = 0; i < _view.Count; i++)
                DrawPoolRow(i, _view[i], width);
            EditorGUILayout.EndScrollView();
            GameCoreEditorUI.EndSplit();
        }

        private void DrawLiveSidebar(List<PoolDebugEntry> source)
        {
            Rect header = GameCoreEditorUI.HeaderRow();
            GUI.Label(header, "Groups", GameCoreEditorUI.HeaderLabel);
            _liveSideScroll = EditorGUILayout.BeginScrollView(_liveSideScroll, GUILayout.ExpandHeight(true));
            for (int g = -1; g < _liveGroups.Count; g++)
            {
                string group = g < 0 ? null : _liveGroups[g];
                int pools = 0, active = 0, total = 0;
                for (int i = 0; i < source.Count; i++)
                {
                    if (group != null && (source[i].Group ?? "Default") != group) continue;
                    pools++;
                    active += source[i].ActiveCount;
                    total += source[i].TotalCount;
                }

                Rect row = GameCoreEditorUI.Row(g + 1, _liveGroup == group, out bool clicked);
                Rect stats = GameCoreEditorUI.TakeRight(ref row, 96f);
                GUI.Label(row, new GUIContent(group ?? "All groups", pools + " pools, " + active + " active of " + total + " instances"),
                    group == null ? BoldRow : GameCoreEditorUI.RowLabel);
                GUI.Label(stats, pools + " · " + active + "/" + total, GameCoreEditorUI.RowLabelRight);
                if (clicked)
                {
                    _liveGroup = group;
                    GameCoreEditorUI.Repaint();
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawGroupStrip(List<PoolDebugEntry> source)
        {
            int pools = 0, active = 0, total = 0;
            for (int i = 0; i < source.Count; i++)
            {
                if (_liveGroup != null && (source[i].Group ?? "Default") != _liveGroup) continue;
                pools++;
                active += source[i].ActiveCount;
                total += source[i].TotalCount;
            }

            Rect rect = GUILayoutUtility.GetRect(10f, 26f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(rect, GameCoreEditorUI.PanelBg);
            Rect clear = GameCoreEditorUI.TakeRight(ref rect, 92f);
            Rect despawn = GameCoreEditorUI.TakeRight(ref rect, 122f);
            string name = _liveGroup ?? "All groups";
            float nameWidth = Mathf.Min(BoldRow.CalcSize(new GUIContent(name)).x + 6f, rect.width * 0.5f);
            GUI.Label(GameCoreEditorUI.TakeLeft(ref rect, nameWidth), name, BoldRow);
            GUI.Label(rect, pools + " pools · " + active + " active / " + total + " instances" + (_live ? "" : " · frozen"), GameCoreEditorUI.RowLabelMuted);

            using (new EditorGUI.DisabledScope(active == 0))
            {
                if (MiniButton(despawn, "Despawn all active", "Return every active instance of " + name + " to its pool"))
                {
                    try
                    {
                        if (_liveGroup == null) _service.DespawnAll();
                        else _service.DespawnGroup(_liveGroup);
                        SetStatus("Despawned " + active + " active instances of " + name + ".");
                    }
                    catch (Exception ex)
                    {
                        Debug.LogException(ex);
                    }
                    Fetch();
                }
            }

            using (new EditorGUI.DisabledScope(_liveGroup == null))
            {
                if (MiniButton(clear, "Clear group…", _liveGroup == null
                        ? "Select a group in the sidebar first"
                        : "Destroy every instance of this group and remove its pools"))
                {
                    if (EditorUtility.DisplayDialog("Clear pool group",
                            "Clear group '" + _liveGroup + "'?\n\nAll " + total + " instances (" + active + " active, " + (total - active) +
                            " pooled) are destroyed and its " + pools + " pools are removed from the running game. " +
                            "Keys registered for these pools stop working until they are prewarmed again. This cannot be undone.",
                            "Clear group", "Cancel"))
                    {
                        try
                        {
                            _service.ClearGroup(_liveGroup);
                            SetStatus("Cleared group '" + _liveGroup + "' (" + total + " instances destroyed).");
                        }
                        catch (Exception ex)
                        {
                            Debug.LogException(ex);
                        }
                        _liveGroup = null;
                        Fetch();
                    }
                    GUIUtility.ExitGUI();
                }
            }
        }

        private static bool ShowSecondary(float width) => width >= 480f;
        private static bool ShowSpark(float width) => width >= 640f;

        private void DrawLiveHeader(float width)
        {
            Rect r = GameCoreEditorUI.HeaderRow();
            GameCoreEditorUI.TakeRight(ref r, ScrollbarWidth);
            if (!_compact) GameCoreEditorUI.TakeLeft(ref r, ThumbWidth);
            if (ShowSpark(width)) GUI.Label(GameCoreEditorUI.TakeRight(ref r, SparkWidth), "Active, last " + HistorySize + " samples", GameCoreEditorUI.HeaderLabel);
            if (_compact) GameCoreEditorUI.TakeRight(ref r, 26f);
            if (ShowSecondary(width))
            {
                if (GameCoreEditorUI.SortHeader(GameCoreEditorUI.TakeRight(ref r, 70f), "Memory", _sort == LiveSort.MostMemory, _sortInvert, true)) SetSort(LiveSort.MostMemory);
                GUI.Label(GameCoreEditorUI.TakeRight(ref r, 38f), "Max", GameCoreEditorUI.HeaderLabel);
            }
            if (GameCoreEditorUI.SortHeader(GameCoreEditorUI.TakeRight(ref r, 44f), "Peak", _sort == LiveSort.HighestPeak, _sortInvert)) SetSort(LiveSort.HighestPeak);
            bool byFill = _sort == LiveSort.FillPercent;
            if (GameCoreEditorUI.SortHeader(GameCoreEditorUI.TakeRight(ref r, 130f), byFill ? "Fill %" : "Active / total",
                    _sort == LiveSort.MostActive || byFill, _sortInvert))
                SetSort(byFill ? LiveSort.FillPercent : LiveSort.MostActive);
            if (GameCoreEditorUI.SortHeader(r, "Pool", _sort == LiveSort.Name, !_sortInvert)) SetSort(LiveSort.Name);
        }

        private void DrawPoolRow(int index, PoolDebugEntry e, float width)
        {
            var key = (e.Group ?? "", e.Name ?? "");
            Rect rect = GUILayoutUtility.GetRect(10f, _compact ? GameCoreEditorUI.RowHeight : 46f, GUILayout.ExpandWidth(true));
            Event ev = Event.current;
            if (GameCoreEditorUI.RowContextClick(rect))
            {
                _selectedPool = key;
                ShowPoolMenu(e);
                return;
            }

            PaintRow(rect, index, _selectedPool == key);
            Rect body = rect;
            if (!_compact)
            {
                Rect thumb = GameCoreEditorUI.Inset(GameCoreEditorUI.TakeLeft(ref body, ThumbWidth), 3f, 3f);
                if (ev.type == EventType.Repaint && e.Prefab != null)
                {
                    Texture preview = AssetPreview.GetAssetPreview(e.Prefab);
                    if (preview == null) preview = AssetPreview.GetMiniThumbnail(e.Prefab);
                    if (preview != null) GUI.DrawTexture(thumb, preview, ScaleMode.ScaleToFit);
                }
            }

            if (ShowSpark(width))
                DrawSparkline(GameCoreEditorUI.TakeRight(ref body, SparkWidth), GetHistory(e, false));

            Rect line1 = _compact ? body : new Rect(body.x, body.y + 1f, body.width, 22f);
            Rect line2 = new Rect(body.x, body.y + 23f, body.width, 22f);

            bool hasEntry = TryGetSuggestionInfo(e, out PoolCatalogEntry catalogEntry, out int suggested);
            bool suggestion = hasEntry && suggested != catalogEntry.PrewarmCount;
            bool raise = suggestion && suggested > catalogEntry.PrewarmCount;

            // ---- line 1: name, fill bar, peak, max, memory
            if (_compact && MiniButton(GameCoreEditorUI.TakeRight(ref line1, 26f), "…", "Actions for this pool"))
                ShowPoolMenu(e);
            if (ShowSecondary(width))
            {
                long memory = EstimateInstanceMemory(e.Prefab) * e.TotalCount;
                Rect memRect = GameCoreEditorUI.TakeRight(ref line1, 70f);
                if (memory > 5L * 1024L * 1024L) GameCoreEditorUI.Pill(new Rect(memRect.x + 4f, memRect.y, memRect.width - 4f, memRect.height), GameCoreEditorUI.FormatSize(memory), GameCoreEditorUI.Bad);
                else GUI.Label(memRect, e.Prefab == null ? "" : GameCoreEditorUI.FormatSize(memory), GameCoreEditorUI.RowLabelRight);
                GUI.Label(GameCoreEditorUI.TakeRight(ref line1, 38f), e.MaxCapacity <= 0 ? "∞" : e.MaxCapacity.ToString(), GameCoreEditorUI.RowLabelMuted);
            }

            Rect peakRect = GameCoreEditorUI.TakeRight(ref line1, 44f);
            if (raise) GameCoreEditorUI.Pill(new Rect(peakRect.x + 4f, peakRect.y, peakRect.width - 4f, peakRect.height), e.PeakActiveCount.ToString(), GameCoreEditorUI.Warn);
            else GUI.Label(peakRect, e.PeakActiveCount.ToString(), GameCoreEditorUI.RowLabel);

            Rect barRect = GameCoreEditorUI.TakeRight(ref line1, 130f);
            float fill = FillOf(e);
            Rect barText = GameCoreEditorUI.TakeRight(ref barRect, 70f);
            GameCoreEditorUI.Bar(GameCoreEditorUI.Inset(barRect, 4f, 0f), fill, fill > 0.8f ? GameCoreEditorUI.Bad : (fill > 0.5f ? GameCoreEditorUI.Warn : GameCoreEditorUI.Good));
            GUI.Label(barText, e.ActiveCount + " / " + e.TotalCount, GameCoreEditorUI.RowLabel);

            string hint = !hasEntry
                ? (_sceneCatalog == null ? "" : "not in catalog " + _sceneCatalog.name)
                : BuildTuningHint(catalogEntry.PrewarmCount, e.PeakActiveCount);
            GUI.Label(line1, new GUIContent(e.Name, e.Name + "  (group " + e.Group + ")" + (string.IsNullOrEmpty(hint) ? "" : "\n" + hint)),
                _compact ? GameCoreEditorUI.RowLabel : BoldRow);

            // ---- line 2: tuning hint and actions
            if (!_compact)
            {
                bool wideActions = width >= 600f;
                if (!wideActions && MiniButton(GameCoreEditorUI.TakeRight(ref line2, 26f), "…", "More actions"))
                    ShowPoolMenu(e);
                if (wideActions)
                {
                    if (MiniButton(GameCoreEditorUI.TakeRight(ref line2, 86f), "Select active", "Select the active instances in the Hierarchy")) SelectActive(e);
                    using (new EditorGUI.DisabledScope(e.Prefab == null))
                        if (MiniButton(GameCoreEditorUI.TakeRight(ref line2, 42f), "Ping", "Ping the prefab in the Project window")) EditorGUIUtility.PingObject(e.Prefab);
                }
                using (new EditorGUI.DisabledScope(e.Prefab == null))
                {
                    if (MiniButton(GameCoreEditorUI.TakeRight(ref line2, 36f), "+10", e.Prefab == null ? "The prefab of this pool is not loaded" : "Prewarm 10 more instances"))
                        PrewarmMore(e, 10);
                    if (MiniButton(GameCoreEditorUI.TakeRight(ref line2, 76f), "Spawn test",
                            e.Prefab == null ? "The prefab of this pool is not loaded" : "Spawn one instance 5 units in front of the Scene view camera"))
                        SpawnTest(e);
                }
                if (suggestion)
                {
                    bool full = width >= 760f;
                    if (MiniButton(GameCoreEditorUI.TakeRight(ref line2, full ? 146f : 50f), full ? "Apply peak as prewarm" : "Apply",
                            "Write PrewarmCount = " + suggested + " to " + _sceneCatalog.name + " (was " + catalogEntry.PrewarmCount + ")"))
                        ApplySuggestion(e);
                }

                Color previous = GUI.contentColor;
                if (raise) GUI.contentColor = new Color(1f, 0.78f, 0.35f);
                GUI.Label(line2, new GUIContent(e.Group + (string.IsNullOrEmpty(hint) ? "" : "  ·  " + hint), hint), raise ? GameCoreEditorUI.RowLabel : GameCoreEditorUI.RowLabelMuted);
                GUI.contentColor = previous;
            }

            if (ev.type == EventType.MouseDown && ev.button == 0 && rect.Contains(ev.mousePosition))
            {
                _selectedPool = key;
                if (ev.clickCount == 2 && e.Prefab != null) EditorGUIUtility.PingObject(e.Prefab);
                ev.Use();
                GameCoreEditorUI.Repaint();
            }
        }

        private bool TryGetSuggestionInfo(PoolDebugEntry e, out PoolCatalogEntry entry, out int suggested)
        {
            TryGetSuggestion(e, out entry, out suggested);
            return entry != null;
        }

        private void ShowPoolMenu(PoolDebugEntry e)
        {
            var menu = new GenericMenu();
            if (e.Prefab != null && _service != null)
            {
                menu.AddItem(new GUIContent("Spawn test"), false, () => SpawnTest(e));
                menu.AddItem(new GUIContent("Prewarm +10"), false, () => PrewarmMore(e, 10));
                menu.AddItem(new GUIContent("Ping prefab"), false, () => EditorGUIUtility.PingObject(e.Prefab));
            }
            else
            {
                menu.AddDisabledItem(new GUIContent("Spawn test"));
                menu.AddDisabledItem(new GUIContent("Prewarm +10"));
                menu.AddDisabledItem(new GUIContent("Ping prefab"));
            }
            menu.AddItem(new GUIContent("Select active instances"), false, () => SelectActive(e));
            menu.AddSeparator("");
            if (TryGetSuggestion(e, out _, out int suggested))
                menu.AddItem(new GUIContent("Apply peak as prewarm (" + suggested + ")"), false, () => ApplySuggestion(e));
            else
                menu.AddDisabledItem(new GUIContent("Apply peak as prewarm"));
            menu.AddItem(new GUIContent("Copy pool name"), false, () => EditorGUIUtility.systemCopyBuffer = e.Name);
            menu.AddItem(new GUIContent("Copy spawn snippet"), false, () => EditorGUIUtility.systemCopyBuffer = BuildSpawnSnippet(e.Name));
            menu.AddItem(new GUIContent("Show only group '" + e.Group + "'"), false, () => _liveGroup = e.Group);
            menu.ShowAsContext();
        }

        private static void DrawSparkline(Rect rect, History history)
        {
            if (Event.current.type != EventType.Repaint) return;
            rect = GameCoreEditorUI.Inset(rect, 4f, 4f);
            EditorGUI.DrawRect(rect, EditorGUIUtility.isProSkin ? new Color(0f, 0f, 0f, 0.22f) : new Color(0f, 0f, 0f, 0.08f));
            if (history == null || history.Count < 2) return;

            int count = history.Count;
            int start = (history.Head - count + HistorySize) % HistorySize;
            float max = 1f;
            for (int i = 0; i < count; i++) max = Mathf.Max(max, history.Samples[(start + i) % HistorySize]);
            float step = (rect.width - 2f) / (HistorySize - 1);
            int offset = HistorySize - count;
            for (int i = 0; i < count; i++)
            {
                float value = history.Samples[(start + i) % HistorySize];
                s_sparkPoints[i] = new Vector3(rect.x + 1f + (offset + i) * step, rect.yMax - 2f - (rect.height - 4f) * (value / max), 0f);
            }

            Color previous = Handles.color;
            Handles.color = GameCoreEditorUI.Accent;
            Handles.DrawAAPolyLine(1.5f, count, s_sparkPoints);
            Handles.color = previous;
        }

        // ================================================================ catalog: static logic

        /// <summary>Problems that break spawning by key: missing prefab, missing or duplicate key, a max size below the prewarm count.</summary>
        public static List<string> FindProblems(PoolCatalogSO catalog)
        {
            var problems = new List<string>();
            CollectProblems(catalog, problems, null);
            return problems;
        }

        private static void CollectProblems(PoolCatalogSO catalog, List<string> problems, string[] perEntry)
        {
            if (catalog == null || catalog.Entries == null) return;
            var seen = new HashSet<string>();
            for (int i = 0; i < catalog.Entries.Count; i++)
            {
                PoolCatalogEntry entry = catalog.Entries[i];
                if (entry == null) continue;
                string label = string.IsNullOrEmpty(entry.AssetKey) ? "Entry #" + (i + 1) : "'" + entry.AssetKey + "'";
                string first = null, second = null;

                if (entry.Prefab == null && string.IsNullOrEmpty(entry.AssetKey))
                    first = label + " has neither a prefab nor an asset key.";
                else if (string.IsNullOrEmpty(entry.AssetKey))
                    first = label + " has no key, so it cannot be spawned by name.";
                else if (!seen.Add(entry.AssetKey))
                    first = "Duplicate key " + label + ": the entries share one pool.";

                if (entry.MaxSize > 0 && entry.PrewarmCount > entry.MaxSize)
                    second = label + " prewarms " + entry.PrewarmCount + " but its max size is " + entry.MaxSize + ".";

                if (first != null) problems.Add(first);
                if (second != null) problems.Add(second);
                if (perEntry != null && i < perEntry.Length)
                    perEntry[i] = first != null && second != null ? first + "\n" + second : (first ?? second);
            }
        }

        /// <summary>Code that spawns a catalog pool by key, e.g. <c>Core.Pool.Spawn("Bullet", position);</c>.</summary>
        public static string BuildSpawnSnippet(string key)
        {
            return "Core.Pool.Spawn(\"" + (key ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\", position);";
        }

        /// <summary>
        /// Adds one entry per prefab (key = prefab name, PrewarmCount 5) to <paramref name="catalog"/> with Undo. Null items and
        /// prefabs that already have an entry are skipped. Returns how many entries were added.
        /// </summary>
        public static int AddPrefabsToCatalog(PoolCatalogSO catalog, IEnumerable<GameObject> prefabs, string group = "Default")
        {
            if (catalog == null || prefabs == null) return 0;
            if (catalog.Entries == null) catalog.Entries = new List<PoolCatalogEntry>();
            var existing = new HashSet<GameObject>();
            for (int i = 0; i < catalog.Entries.Count; i++)
                if (catalog.Entries[i] != null && catalog.Entries[i].Prefab != null) existing.Add(catalog.Entries[i].Prefab);

            var toAdd = new List<GameObject>();
            foreach (GameObject prefab in prefabs)
                if (prefab != null && existing.Add(prefab)) toAdd.Add(prefab);
            if (toAdd.Count == 0) return 0;

            Undo.RecordObject(catalog, "Add pool prefabs");
            for (int i = 0; i < toAdd.Count; i++)
                catalog.Entries.Add(new PoolCatalogEntry { Group = string.IsNullOrEmpty(group) ? "Default" : group, AssetKey = toAdd[i].name, Prefab = toAdd[i] });
            EditorUtility.SetDirty(catalog);
            s_catalogVersion++;
            return toAdd.Count;
        }

        /// <summary>Order used by "Sort by group then key": group, then key (both case-insensitive; an empty group counts as "Default").</summary>
        public static int CompareByGroupThenKey(PoolCatalogEntry a, PoolCatalogEntry b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a == null) return 1;
            if (b == null) return -1;
            int c = string.Compare(GroupOf(a), GroupOf(b), StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.Compare(a.AssetKey ?? "", b.AssetKey ?? "", StringComparison.OrdinalIgnoreCase);
        }

        private static string GroupOf(PoolCatalogEntry entry) => string.IsNullOrEmpty(entry.Group) ? "Default" : entry.Group;

        private static List<GameObject> PrefabAssetsIn(UnityEngine.Object[] objects)
        {
            var result = new List<GameObject>();
            if (objects == null) return result;
            for (int i = 0; i < objects.Length; i++)
                if (objects[i] is GameObject go && PrefabUtility.IsPartOfPrefabAsset(go) && go.transform.parent == null) result.Add(go);
            return result;
        }

        // ================================================================ catalog: data

        private void RefreshCatalogList()
        {
            _catalogs.Clear();
            string[] guids = AssetDatabase.FindAssets("t:PoolCatalogSO");
            for (int i = 0; i < guids.Length; i++)
            {
                var asset = AssetDatabase.LoadAssetAtPath<PoolCatalogSO>(AssetDatabase.GUIDToAssetPath(guids[i]));
                if (asset != null && !_catalogs.Contains(asset)) _catalogs.Add(asset);
            }
            _catalogs.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            _catalogNames = new string[_catalogs.Count];
            for (int i = 0; i < _catalogs.Count; i++)
                _catalogNames[i] = (i + 1) + ". " + _catalogs[i].name.Replace('/', '-');
        }

        private void SetCatalog(PoolCatalogSO catalog)
        {
            _catalog = catalog;
            _selection.Clear();
            _anchorRow = -1;
            _catalogGroup = null;
            _rowsDirty = true;
            string path = catalog != null ? AssetDatabase.GetAssetPath(catalog) : "";
            EditorPrefs.SetString(Prefs + "CatalogGuid", string.IsNullOrEmpty(path) ? "" : AssetDatabase.AssetPathToGUID(path));
            if (catalog != null && !_catalogs.Contains(catalog)) RefreshCatalogList();
            Validate();
            SetStatus("");
        }

        private void Validate()
        {
            _problems.Clear();
            _catalogGroups.Clear();
            _groupCounts.Clear();
            if (_catalog == null || _catalog.Entries == null)
            {
                _entryProblems = new string[0];
                return;
            }

            _entryProblems = new string[_catalog.Entries.Count];
            CollectProblems(_catalog, _problems, _entryProblems);
            for (int i = 0; i < _catalog.Entries.Count; i++)
            {
                if (_catalog.Entries[i] == null) continue;
                string group = GroupOf(_catalog.Entries[i]);
                if (_groupCounts.TryGetValue(group, out int count)) _groupCounts[group] = count + 1;
                else
                {
                    _groupCounts[group] = 1;
                    _catalogGroups.Add(group);
                }
            }
            _catalogGroups.Sort(StringComparer.OrdinalIgnoreCase);
        }

        private void RebuildRows()
        {
            _rowsDirty = false;
            _rows.Clear();
            if (_catalog == null) return;
            List<PoolCatalogEntry> entries = _catalog.Entries;
            for (int i = 0; i < entries.Count; i++)
            {
                PoolCatalogEntry entry = entries[i];
                if (entry == null) continue;
                if (_catalogGroup != null && GroupOf(entry) != _catalogGroup) continue;
                if (_onlyProblems && (i >= _entryProblems.Length || _entryProblems[i] == null)) continue;
                if (!GameCoreEditorUI.Matches(entry.AssetKey, _search) && !GameCoreEditorUI.Matches(entry.Group, _search) &&
                    !(entry.Prefab != null && GameCoreEditorUI.Matches(entry.Prefab.name, _search)))
                    continue;
                _rows.Add(i);
            }

            if (_sortColumn >= 0)
            {
                _rows.Sort((x, y) =>
                {
                    PoolCatalogEntry a = entries[x], b = entries[y];
                    int c;
                    switch (_sortColumn)
                    {
                        case 0: c = string.Compare(GroupOf(a), GroupOf(b), StringComparison.OrdinalIgnoreCase); break;
                        case 1: c = string.Compare(a.AssetKey ?? "", b.AssetKey ?? "", StringComparison.OrdinalIgnoreCase); break;
                        case 2: c = string.Compare(a.Prefab != null ? a.Prefab.name : "", b.Prefab != null ? b.Prefab.name : "", StringComparison.OrdinalIgnoreCase); break;
                        case 3: c = a.PrewarmCount.CompareTo(b.PrewarmCount); break;
                        default: c = a.MaxSize.CompareTo(b.MaxSize); break;
                    }
                    if (c == 0) c = x.CompareTo(y);
                    return _sortAscending ? c : -c;
                });
            }

            _selection.RemoveWhere(i => i >= entries.Count);
            _anchorRow = Mathf.Min(_anchorRow, _rows.Count - 1);
        }

        private void Changed(string status)
        {
            EditorUtility.SetDirty(_catalog);
            _rowsDirty = true;
            Validate();
            if (status != null) SetStatus(status);
            GameCoreEditorUI.Repaint();
        }

        private List<int> SelectionDescending()
        {
            var list = new List<int>(_selection);
            list.Sort((a, b) => b.CompareTo(a));
            return list;
        }

        // ================================================================ catalog: actions

        private void CreateCatalog()
        {
            string path = EditorUtility.SaveFilePanelInProject("Create Pool Catalog", "PoolCatalogSO", "asset", "Where should the pool catalog be saved?");
            if (string.IsNullOrEmpty(path)) return;
            var asset = ScriptableObject.CreateInstance<PoolCatalogSO>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            RefreshCatalogList();
            SetCatalog(asset);
            EditorGUIUtility.PingObject(asset);
            SetStatus("Created " + path + ". Assign it to GameCoreRoot > Pool Catalog (sidebar: Assign).");
        }

        private void AddRow()
        {
            Undo.RecordObject(_catalog, "Add pool entry");
            _catalog.Entries.Add(new PoolCatalogEntry { Group = _catalogGroup ?? "Default" });
            _selection.Clear();
            _selection.Add(_catalog.Entries.Count - 1);
            _scrollToEnd = true;
            Changed("Added an empty row. Drop a prefab on it or type an Addressables key.");
        }

        private void AddPrefabs(List<GameObject> prefabs)
        {
            if (prefabs.Count == 0)
            {
                SetStatus("Select one or more prefab assets in the Project window first.", MessageType.Warning);
                return;
            }
            int added = AddPrefabsToCatalog(_catalog, prefabs, _catalogGroup ?? "Default");
            _scrollToEnd = added > 0;
            Changed(added > 0
                ? "Added " + added + " prefabs to group '" + (_catalogGroup ?? "Default") + "'" + (added < prefabs.Count ? " (" + (prefabs.Count - added) + " were already in the catalog)." : ".")
                : "Nothing added: the selected prefabs are already in the catalog.");
        }

        private void DuplicateSelection()
        {
            if (_catalog == null || _selection.Count == 0) return;
            Undo.RecordObject(_catalog, "Duplicate pool entries");
            List<int> indices = SelectionDescending();
            for (int i = 0; i < indices.Count; i++)
            {
                PoolCatalogEntry source = _catalog.Entries[indices[i]];
                if (source == null) continue;
                _catalog.Entries.Insert(indices[i] + 1, new PoolCatalogEntry
                {
                    Group = source.Group,
                    AssetKey = string.IsNullOrEmpty(source.AssetKey) ? "" : source.AssetKey + "_Copy",
                    Prefab = source.Prefab,
                    PrewarmCount = source.PrewarmCount,
                    MaxSize = source.MaxSize,
                    LimitMode = source.LimitMode,
                    SpreadItemsPerFrame = source.SpreadItemsPerFrame,
                    SceneBound = source.SceneBound
                });
            }
            _selection.Clear();
            Changed("Duplicated " + indices.Count + " entries (keys got the suffix _Copy).");
        }

        private void MoveSelection(string group)
        {
            if (_catalog == null || _selection.Count == 0) return;
            Undo.RecordObject(_catalog, "Move pool entries to group");
            foreach (int index in _selection)
                if (index < _catalog.Entries.Count && _catalog.Entries[index] != null) _catalog.Entries[index].Group = group;
            Changed("Moved " + _selection.Count + " entries to group '" + group + "'.");
        }

        /// <summary>Asks, then removes the selected entries. Returns true when something was removed.</summary>
        private bool RemoveSelection()
        {
            if (_catalog == null || _selection.Count == 0) return false;
            List<int> indices = SelectionDescending();
            string what = indices.Count == 1
                ? "'" + DisplayKey(_catalog.Entries[indices[0]], indices[0]) + "'"
                : indices.Count + " entries";
            if (!EditorUtility.DisplayDialog("Remove pool entries",
                    "Remove " + what + " from " + _catalog.name + "?\n\nThe pools are no longer prewarmed at boot and their keys stop working with Core.Pool.Spawn. Undo (Ctrl+Z) restores them.",
                    "Remove", "Cancel"))
                return false;

            Undo.RecordObject(_catalog, "Remove pool entries");
            for (int i = 0; i < indices.Count; i++)
                if (indices[i] < _catalog.Entries.Count) _catalog.Entries.RemoveAt(indices[i]);
            _selection.Clear();
            _anchorRow = -1;
            Changed("Removed " + what + ".");
            return true;
        }

        private void SortAsset()
        {
            Undo.RecordObject(_catalog, "Sort pool catalog");
            _catalog.Entries.Sort(CompareByGroupThenKey);
            _selection.Clear();
            _sortColumn = -1;
            Changed("Sorted " + _catalog.Entries.Count + " entries by group, then key.");
        }

        private void RemoveUnusable()
        {
            int count = 0;
            for (int i = 0; i < _catalog.Entries.Count; i++)
            {
                PoolCatalogEntry entry = _catalog.Entries[i];
                if (entry == null || (entry.Prefab == null && string.IsNullOrEmpty(entry.AssetKey))) count++;
            }
            if (count == 0)
            {
                EditorUtility.DisplayDialog("Remove entries without prefab or key", "Every entry has a prefab or an asset key. Nothing to remove.", "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("Remove entries without prefab or key",
                    count + " entries of " + _catalog.name + " have neither a prefab nor an asset key and can never spawn anything.\n\nRemove them? Their group, prewarm and max settings are lost (Undo restores them).",
                    "Remove " + count, "Cancel"))
                return;

            Undo.RecordObject(_catalog, "Remove unusable pool entries");
            _catalog.Entries.RemoveAll(entry => entry == null || (entry.Prefab == null && string.IsNullOrEmpty(entry.AssetKey)));
            _selection.Clear();
            Changed("Removed " + count + " entries without prefab or key.");
        }

        private void AssignToScene()
        {
            if (_sceneOwner == null || _catalog == null) return;
            if (_sceneCatalog != null && !EditorUtility.DisplayDialog("Assign pool catalog",
                    _sceneOwner.GetType().Name + " currently uses '" + _sceneCatalog.name + "'. Replace it with '" + _catalog.name + "'? The scene is marked dirty; Undo restores the old reference.",
                    "Replace", "Cancel"))
                return;

            using (var so = new SerializedObject(_sceneOwner))
            {
                SerializedProperty property = so.FindProperty("_poolCatalog");
                if (property == null)
                {
                    SetStatus("Could not find the pool catalog field on " + _sceneOwner.GetType().Name + ".", MessageType.Error);
                    return;
                }
                property.objectReferenceValue = _catalog;
                so.ApplyModifiedProperties();
            }
            _nextSceneLookup = 0;
            SetStatus("'" + _catalog.name + "' is now the pool catalog of " + _sceneOwner.name + ". Save the scene to keep it.");
        }

        private static string DisplayKey(PoolCatalogEntry entry, int index)
        {
            if (entry == null) return "Entry #" + (index + 1);
            if (!string.IsNullOrEmpty(entry.AssetKey)) return entry.AssetKey;
            return entry.Prefab != null ? entry.Prefab.name : "Entry #" + (index + 1);
        }

        // ================================================================ catalog: GUI

        private void DrawCatalogToolbar()
        {
            GameCoreEditorUI.BeginToolbar();
            int current = _catalog != null ? _catalogs.IndexOf(_catalog) : -1;
            int picked = EditorGUILayout.Popup(current, _catalogNames, EditorStyles.toolbarPopup, GUILayout.Width(130f));
            var field = (PoolCatalogSO)EditorGUILayout.ObjectField(_catalog, typeof(PoolCatalogSO), false, GUILayout.MinWidth(80f), GUILayout.MaxWidth(170f));
            bool create = GameCoreEditorUI.ToolbarButton("New…", 0f, "Create a new PoolCatalogSO asset");
            using (new EditorGUI.DisabledScope(_catalog == null))
                if (GameCoreEditorUI.ToolbarButton("Ping", 0f, "Ping the catalog asset in the Project window")) EditorGUIUtility.PingObject(_catalog);
            GUILayout.FlexibleSpace();
            bool onlyProblems = GameCoreEditorUI.ToolbarToggle(_onlyProblems, "Problems " + _problems.Count, 0f, "Show only entries with a problem");
            GameCoreEditorUI.EndToolbar();

            if (onlyProblems != _onlyProblems)
            {
                _onlyProblems = onlyProblems;
                _rowsDirty = true;
            }

            PoolCatalogSO wanted = _catalog;
            if (picked != current && picked >= 0 && picked < _catalogs.Count) wanted = _catalogs[picked];
            else if (field != _catalog) wanted = field;
            if (create)
            {
                CreateCatalog();
                GUIUtility.ExitGUI();
            }
            if (wanted != _catalog)
            {
                SetCatalog(wanted);
                GUIUtility.ExitGUI();
            }
        }

        private void DrawCatalog()
        {
            if (_catalog == null)
            {
                GameCoreEditorUI.EmptyStateFill(_catalogs.Count == 0
                    ? "This project has no PoolCatalogSO yet.\nClick \"New…\" in the toolbar to create one, then assign it to GameCoreRoot > Pool Catalog."
                    : "Pick a pool catalog in the toolbar.");
                return;
            }

            float paneWidth = GameCoreEditorUI.PaneWidth;
            GameCoreEditorUI.BeginSplit(_catalogSplit, paneWidth);
            DrawCatalogSidebar();
            GameCoreEditorUI.SplitDivider(_catalogSplit);

            float width = paneWidth - _catalogSplit.LeftWidth - 1f;
            DrawCatalogHeader(width);
            if (_scrollToEnd && Event.current.type == EventType.Layout)
            {
                _scrollToEnd = false;
                _catalogScroll.y = float.MaxValue;
            }
            _catalogScroll = EditorGUILayout.BeginScrollView(_catalogScroll, GUILayout.ExpandHeight(true));
            if (_rows.Count == 0)
            {
                GUILayout.Label(_catalog.Entries.Count == 0
                        ? "This catalog is empty.\nDrag prefabs here, or select prefabs in the Project window and click \"Add selected prefabs\"."
                        : "No entry matches the current search, group and problem filters.",
                    GameCoreEditorUI.EmptyState);
            }
            for (int i = 0; i < _rows.Count; i++)
                DrawCatalogRow(i, _rows[i], width);
            EditorGUILayout.EndScrollView();
            HandlePrefabDrop(GUILayoutUtility.GetLastRect());
            HandleDeleteKey();
            DrawCatalogButtons(width);
            GameCoreEditorUI.EndSplit();
        }

        private void DrawCatalogSidebar()
        {
            GUI.Label(GameCoreEditorUI.HeaderRow(), "Groups", GameCoreEditorUI.HeaderLabel);
            _catalogSideScroll = EditorGUILayout.BeginScrollView(_catalogSideScroll, GUILayout.ExpandHeight(true));
            for (int g = -1; g < _catalogGroups.Count; g++)
            {
                string group = g < 0 ? null : _catalogGroups[g];
                int count = group == null ? _catalog.Entries.Count : (_groupCounts.TryGetValue(group, out int found) ? found : 0);
                Rect row = GameCoreEditorUI.Row(g + 1, _catalogGroup == group, out bool clicked);
                GUI.Label(GameCoreEditorUI.TakeRight(ref row, 40f), count.ToString(), GameCoreEditorUI.RowLabelRight);
                GUI.Label(row, group ?? "All groups", group == null ? BoldRow : GameCoreEditorUI.RowLabel);
                if (clicked)
                {
                    _catalogGroup = group;
                    _rowsDirty = true;
                    GameCoreEditorUI.Repaint();
                }
            }
            EditorGUILayout.EndScrollView();

            GameCoreEditorUI.HorizontalLine();
            string note;
            if (_sceneOwner == null) note = "No GameCoreRoot or PoolingInstallerBehaviour in the open scene.";
            else if (_sceneCatalog == null) note = _sceneOwner.GetType().Name + " in the open scene has no pool catalog assigned.";
            else if (_sceneCatalog == _catalog) note = "The open scene boots with this catalog.";
            else note = "The open scene boots with '" + _sceneCatalog.name + "', not with the catalog shown here.";
            GUILayout.Label(note, GameCoreEditorUI.WrapMini);
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(_sceneCatalog == null || _sceneCatalog == _catalog))
            {
                if (GUILayout.Button(new GUIContent("Select", "Show the catalog the open scene uses"), EditorStyles.miniButton))
                {
                    SetCatalog(_sceneCatalog);
                    GUIUtility.ExitGUI();
                }
            }
            using (new EditorGUI.DisabledScope(_sceneOwner == null || _sceneCatalog == _catalog || Application.isPlaying))
            {
                if (GUILayout.Button(new GUIContent("Assign", Application.isPlaying
                        ? "Leave Play Mode to change the scene"
                        : "Make the scene's installer boot with the catalog shown here"), EditorStyles.miniButton))
                {
                    AssignToScene();
                    GUIUtility.ExitGUI();
                }
            }
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(4f);
        }

        private static bool WideColumns(float width) => width >= 640f;

        private void DrawCatalogHeader(float width)
        {
            bool wide = WideColumns(width);
            Rect r = GameCoreEditorUI.HeaderRow();
            GameCoreEditorUI.TakeRight(ref r, ScrollbarWidth);
            GameCoreEditorUI.TakeRight(ref r, 24f);
            if (wide)
            {
                GUI.Label(GameCoreEditorUI.TakeRight(ref r, 44f), new GUIContent("Scene", "Scene bound: the whole group is cleared when a scene unloads"), GameCoreEditorUI.HeaderLabel);
                GUI.Label(GameCoreEditorUI.TakeRight(ref r, 54f), new GUIContent("Spread", "Instances created per frame while prewarming an Addressables key (0 = all at once)"), GameCoreEditorUI.HeaderLabel);
                GUI.Label(GameCoreEditorUI.TakeRight(ref r, 104f), "Limit mode", GameCoreEditorUI.HeaderLabel);
            }
            CatalogSortHeader(GameCoreEditorUI.TakeRight(ref r, 46f), "Max", 4);
            CatalogSortHeader(GameCoreEditorUI.TakeRight(ref r, 58f), "Prewarm", 3);
            CatalogSortHeader(GameCoreEditorUI.TakeRight(ref r, wide ? 140f : 104f), "Prefab", 2);
            GameCoreEditorUI.TakeLeft(ref r, 22f);
            CatalogSortHeader(GameCoreEditorUI.TakeLeft(ref r, wide ? 110f : 86f), "Group", 0);
            CatalogSortHeader(r, "Key", 1);
        }

        private void CatalogSortHeader(Rect rect, string text, int column)
        {
            if (!GameCoreEditorUI.SortHeader(rect, text, _sortColumn == column, _sortAscending)) return;
            if (_sortColumn != column)
            {
                _sortColumn = column;
                _sortAscending = true;
            }
            else if (_sortAscending) _sortAscending = false;
            else _sortColumn = -1; // third click: back to asset order
            _rowsDirty = true;
        }

        private static Rect Cell(Rect rect) => new Rect(rect.x + 2f, rect.y + 2f, rect.width - 4f, rect.height - 4f);

        private void DrawCatalogRow(int row, int index, float width)
        {
            Rect rect = GUILayoutUtility.GetRect(10f, GameCoreEditorUI.RowHeight, GUILayout.ExpandWidth(true));
            if (index >= _catalog.Entries.Count || _catalog.Entries[index] == null) return;
            PoolCatalogEntry entry = _catalog.Entries[index];
            Event ev = Event.current;
            bool selected = _selection.Contains(index);

            // Right-click is handled before the fields so the row menu wins over the text field menu.
            if (GameCoreEditorUI.RowContextClick(rect))
            {
                if (!selected)
                {
                    _selection.Clear();
                    _selection.Add(index);
                    _anchorRow = row;
                }
                ShowCatalogMenu(index);
                return;
            }

            PaintRow(rect, row, selected);
            bool wide = WideColumns(width);
            Rect r = rect;
            Rect removeRect = GameCoreEditorUI.TakeRight(ref r, 24f);
            Rect sceneRect = default, spreadRect = default, limitRect = default;
            if (wide)
            {
                sceneRect = GameCoreEditorUI.TakeRight(ref r, 44f);
                spreadRect = GameCoreEditorUI.TakeRight(ref r, 54f);
                limitRect = GameCoreEditorUI.TakeRight(ref r, 104f);
            }
            Rect maxRect = GameCoreEditorUI.TakeRight(ref r, 46f);
            Rect prewarmRect = GameCoreEditorUI.TakeRight(ref r, 58f);
            Rect prefabRect = GameCoreEditorUI.TakeRight(ref r, wide ? 140f : 104f);
            Rect iconRect = GameCoreEditorUI.TakeLeft(ref r, 22f);
            Rect groupRect = GameCoreEditorUI.TakeLeft(ref r, wide ? 110f : 86f);
            Rect groupMenuRect = GameCoreEditorUI.TakeRight(ref groupRect, 18f);
            Rect keyRect = r;

            string problem = index < _entryProblems.Length ? _entryProblems[index] : null;
            if (problem != null)
                GUI.Label(iconRect, GameCoreEditorUI.Icon("console.warnicon.sml", problem));

            EditorGUI.BeginChangeCheck();
            string group = EditorGUI.TextField(new Rect(groupRect.x + 2f, groupRect.y + 2f, groupRect.width - 2f, groupRect.height - 4f), entry.Group ?? "");
            string key = EditorGUI.TextField(Cell(keyRect), entry.AssetKey ?? "");
            var prefab = (GameObject)EditorGUI.ObjectField(Cell(prefabRect), entry.Prefab, typeof(GameObject), false);
            int prewarm = EditorGUI.IntField(Cell(prewarmRect), entry.PrewarmCount);
            int max = EditorGUI.IntField(Cell(maxRect), entry.MaxSize);
            PoolLimitMode limit = entry.LimitMode;
            int spread = entry.SpreadItemsPerFrame;
            bool sceneBound = entry.SceneBound;
            if (wide)
            {
                limit = (PoolLimitMode)EditorGUI.EnumPopup(Cell(limitRect), entry.LimitMode);
                spread = EditorGUI.IntField(Cell(spreadRect), entry.SpreadItemsPerFrame);
                sceneBound = EditorGUI.Toggle(new Rect(sceneRect.x + 12f, sceneRect.y + 2f, 18f, 18f), entry.SceneBound);
            }
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_catalog, "Edit pool entry");
                if (prefab != entry.Prefab && prefab != null && string.IsNullOrEmpty(key)) key = prefab.name;
                entry.Group = group;
                entry.AssetKey = key;
                entry.Prefab = prefab;
                entry.PrewarmCount = Mathf.Max(0, prewarm);
                entry.MaxSize = Mathf.Max(0, max);
                entry.LimitMode = limit;
                entry.SpreadItemsPerFrame = Mathf.Max(0, spread);
                entry.SceneBound = sceneBound;
                EditorUtility.SetDirty(_catalog);
                Validate();
            }

            if (EditorGUI.DropdownButton(new Rect(groupMenuRect.x, groupMenuRect.y + 2f, groupMenuRect.width, groupMenuRect.height - 4f),
                    new GUIContent("", "Pick an existing group"), FocusType.Passive))
            {
                if (!selected)
                {
                    _selection.Clear();
                    _selection.Add(index);
                }
                var menu = new GenericMenu();
                AddGroupItems(menu, "", entry);
                menu.DropDown(groupMenuRect);
            }

            if (GUI.Button(Cell(removeRect), new GUIContent("✕", "Remove this entry"), IconButton))
            {
                _selection.Clear();
                _selection.Add(index);
                RemoveSelection();
                GUIUtility.ExitGUI();
            }

            if (ev.type == EventType.MouseDown && ev.button == 0 && rect.Contains(ev.mousePosition))
            {
                if (ev.shift && _anchorRow >= 0 && _anchorRow < _rows.Count)
                {
                    if (!ev.control && !ev.command) _selection.Clear();
                    for (int i = Mathf.Min(_anchorRow, row); i <= Mathf.Max(_anchorRow, row); i++) _selection.Add(_rows[i]);
                }
                else if (ev.control || ev.command)
                {
                    if (!_selection.Remove(index)) _selection.Add(index);
                    _anchorRow = row;
                }
                else
                {
                    _selection.Clear();
                    _selection.Add(index);
                    _anchorRow = row;
                }
                GUI.FocusControl(null);
                ev.Use();
                GameCoreEditorUI.Repaint();
            }
        }

        private void AddGroupItems(GenericMenu menu, string prefix, PoolCatalogEntry current)
        {
            bool hasDefault = false;
            for (int i = 0; i < _catalogGroups.Count; i++)
            {
                string group = _catalogGroups[i];
                hasDefault |= group == "Default";
                menu.AddItem(new GUIContent(prefix + group), current != null && _selection.Count <= 1 && GroupOf(current) == group, () => MoveSelection(group));
            }
            if (!hasDefault) menu.AddItem(new GUIContent(prefix + "Default"), false, () => MoveSelection("Default"));
        }

        private void ShowCatalogMenu(int index)
        {
            PoolCatalogEntry entry = _catalog.Entries[index];
            string suffix = _selection.Count > 1 ? " (" + _selection.Count + " entries)" : "";
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Duplicate" + suffix), false, DuplicateSelection);
            if (entry.Prefab != null) menu.AddItem(new GUIContent("Ping prefab"), false, () => EditorGUIUtility.PingObject(entry.Prefab));
            else menu.AddDisabledItem(new GUIContent("Ping prefab"));
            if (!string.IsNullOrEmpty(entry.AssetKey))
                menu.AddItem(new GUIContent("Copy Core.Pool.Spawn snippet"), false, () =>
                {
                    EditorGUIUtility.systemCopyBuffer = BuildSpawnSnippet(entry.AssetKey);
                    SetStatus("Copied: " + BuildSpawnSnippet(entry.AssetKey));
                });
            else menu.AddDisabledItem(new GUIContent("Copy Core.Pool.Spawn snippet"));
            AddGroupItems(menu, "Move to group" + suffix + "/", null);
            menu.AddItem(new GUIContent("Edit all fields in the Inspector"), false, () => Selection.activeObject = _catalog);
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Remove" + suffix + "…"), false, () => RemoveSelection());
            menu.ShowAsContext();
        }

        private void HandlePrefabDrop(Rect area)
        {
            Event ev = Event.current;
            if ((ev.type != EventType.DragUpdated && ev.type != EventType.DragPerform) || !area.Contains(ev.mousePosition)) return;
            List<GameObject> prefabs = PrefabAssetsIn(DragAndDrop.objectReferences);
            if (prefabs.Count == 0) return;
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (ev.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                AddPrefabs(prefabs);
            }
            ev.Use();
        }

        private void HandleDeleteKey()
        {
            Event ev = Event.current;
            if (ev.type != EventType.KeyDown || ev.keyCode != KeyCode.Delete || _selection.Count == 0) return;
            if (GUIUtility.keyboardControl != 0 || EditorGUIUtility.editingTextField) return;
            ev.Use();
            RemoveSelection();
            GUIUtility.ExitGUI();
        }

        private void DrawCatalogButtons(float width)
        {
            GameCoreEditorUI.BeginToolbar();
            if (GameCoreEditorUI.ToolbarButton("＋ Add row", 0f, "Add an empty entry to " + (_catalogGroup ?? "Default"))) AddRow();
            if (GameCoreEditorUI.ToolbarButton("Add selected prefabs", 0f, "Add the prefabs selected in the Project window (key = prefab name)"))
                AddPrefabs(PrefabAssetsIn(Selection.GetFiltered(typeof(GameObject), SelectionMode.Assets)));

            if (_selection.Count > 1)
            {
                if (EditorGUILayout.DropdownButton(new GUIContent("Move " + _selection.Count), FocusType.Passive, EditorStyles.toolbarDropDown, GUILayout.ExpandWidth(false)))
                {
                    var menu = new GenericMenu();
                    AddGroupItems(menu, "", null);
                    menu.ShowAsContext();
                }
                if (GameCoreEditorUI.ToolbarButton("Remove " + _selection.Count + "…"))
                {
                    RemoveSelection();
                    GUIUtility.ExitGUI();
                }
            }

            GUILayout.FlexibleSpace();
            if (width >= 700f)
            {
                if (GameCoreEditorUI.ToolbarButton("Sort by group then key", 0f, "Reorder the entries inside the asset")) SortAsset();
                if (GameCoreEditorUI.ToolbarButton("Remove entries without prefab or key…"))
                {
                    RemoveUnusable();
                    GUIUtility.ExitGUI();
                }
            }
            else if (EditorGUILayout.DropdownButton(new GUIContent("More"), FocusType.Passive, EditorStyles.toolbarDropDown, GUILayout.Width(54f)))
            {
                var menu = new GenericMenu();
                menu.AddItem(new GUIContent("Sort by group then key"), false, SortAsset);
                menu.AddItem(new GUIContent("Remove entries without prefab or key…"), false, RemoveUnusable);
                menu.ShowAsContext();
            }
            GameCoreEditorUI.EndToolbar();
        }

        // ================================================================ menu items

        [MenuItem("GameCore/Pooling/Pool Manager (Hub)", false, 22)]
        private static void OpenInHub() => GameCoreDashboardWindow.Open("core.pool");

        [MenuItem("GameCore/Pooling/Pool Manager (Window)", false, 23)]
        private static void OpenInWindow() => GameCoreToolWindow.Open<PoolDashboardTab>("GameCore Pools", new Vector2(760f, 480f));

        [MenuItem("Assets/GameCore/Add To Pool Catalog", true)]
        private static bool AddToCatalogValidate()
        {
            return PrefabAssetsIn(Selection.GetFiltered(typeof(GameObject), SelectionMode.Assets)).Count > 0;
        }

        [MenuItem("Assets/GameCore/Add To Pool Catalog", false, 2000)]
        private static void AddToCatalogMenu()
        {
            List<GameObject> prefabs = PrefabAssetsIn(Selection.GetFiltered(typeof(GameObject), SelectionMode.Assets));
            if (prefabs.Count == 0) return;

            PoolCatalogSO catalog = FindSceneCatalog(out _);
            if (catalog == null)
            {
                string guid = EditorPrefs.GetString(Prefs + "CatalogGuid", "");
                if (!string.IsNullOrEmpty(guid)) catalog = AssetDatabase.LoadAssetAtPath<PoolCatalogSO>(AssetDatabase.GUIDToAssetPath(guid));
            }
            if (catalog == null)
            {
                string[] guids = AssetDatabase.FindAssets("t:PoolCatalogSO");
                if (guids.Length > 0) catalog = AssetDatabase.LoadAssetAtPath<PoolCatalogSO>(AssetDatabase.GUIDToAssetPath(guids[0]));
            }
            if (catalog == null)
            {
                EditorUtility.DisplayDialog("Add To Pool Catalog",
                    "This project has no PoolCatalogSO yet. Open GameCore > Pooling > Pool Manager and click \"New…\" in the Catalog mode first.", "OK");
                return;
            }

            int added = AddPrefabsToCatalog(catalog, prefabs);
            if (added > 0) AssetDatabase.SaveAssetIfDirty(catalog);
            Debug.Log("[GameCore] Added " + added + " of " + prefabs.Count + " selected prefabs to pool catalog '" + catalog.name + "'" +
                      (added < prefabs.Count ? " (the others were already in it)." : "."), catalog);
            EditorGUIUtility.PingObject(catalog);
        }
    }
}
#endif
