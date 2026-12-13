#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Editor.UITools;
using GameCore.Kernel;
using GameCore.UI;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// UI manager with three modes: "Catalog" (edit any UICatalogSO and the view settings stored on the prefabs),
    /// "Live" (open / close views of the running UIService, with a transition history) and "Create View"
    /// (scripts + prefab + catalog entry in one run, see <see cref="UIViewScaffolder"/>).
    /// </summary>
    public sealed class UIDashboardTab : IGameCoreDashboardTab, IGameCoreFillTab
    {
        public enum Mode { Catalog = 0, Live = 1, Create = 2 }

        private const string Prefs = "GameCore.UI.";
        private const int FilterAll = -2;
        private const int FilterKeyOnly = -1;
        private const int HistoryLimit = 50;

        private static readonly UILayer[] s_Layers = (UILayer[])Enum.GetValues(typeof(UILayer));
        private static readonly Dictionary<Type, Type> s_PresenterCache = new Dictionary<Type, Type>();
        private static readonly List<string> s_NoStrings = new List<string>();
        private static Texture s_WarnIcon;

        private sealed class Row
        {
            public int Index;
            public UIViewCatalogEntry Entry;
            public UIViewBase View;
            public int Layer = FilterKeyOnly;
            public string TypeName;
            public string PrefabName;
            public bool Backdrop;
            public string Problem;
        }

        private sealed class LiveRow
        {
            public Type Type;
            public int State; // 0 = not created, 1 = hidden, 2 = open
            public string Layer;
        }

        private struct Cols
        {
            public Rect Layer, View, Prefab, Key, Preload, Backdrop, Problem, Remove;
            public bool ShowPrefab, ShowKey, ShowPreload, ShowBackdrop;
        }

        // shared
        private Mode _mode;
        private Action _deferred;
        private string _status = "";
        private MessageType _statusType = MessageType.None;
        private readonly List<UICatalogSO> _catalogs = new List<UICatalogSO>();
        private string[] _catalogNames = new string[0];
        private UICatalogSO _catalog;
        private GameCoreRoot _sceneRoot;

        // catalog mode
        private readonly List<Row> _rows = new List<Row>();
        private readonly List<Row> _visible = new List<Row>();
        private readonly int[] _layerCounts = new int[s_Layers.Length];
        private int _keyOnlyCount;
        private int _problemCount;
        private string _firstProblem;
        private string _search = "";
        private bool _problemsOnly;
        private int _layerFilter = FilterAll;
        private int _sortColumn;
        private bool _sortAscending = true;
        private int _selectedIndex = -1;
        private bool _showDetail = true;
        private float _detailWidth = 290f;
        private readonly SplitState _split = new SplitState(420f) { MinLeft = 230f, MinRight = 200f };
        private Vector2 _sidebarScroll, _tableScroll, _detailScroll;
        private Row _detailRow;
        private Type _detailType, _detailPresenter, _detailModel;
        private List<string> _detailUnassigned = s_NoStrings;
        private SerializedObject _detailObject;

        // live mode
        private UIService _liveUi;
        private string _liveMessage;
        private readonly List<LiveRow> _liveRows = new List<LiveRow>();
        private readonly Dictionary<Type, bool> _lastSnapshot = new Dictionary<Type, bool>();
        private readonly Dictionary<Type, string> _liveLayerCache = new Dictionary<Type, string>();
        private readonly List<string> _history = new List<string>();
        private readonly SplitState _liveSplit = new SplitState(440f) { MinLeft = 300f, MinRight = 170f };
        private Vector2 _liveScroll, _historyScroll;

        // create mode
        private ViewScaffoldOptions _create = new ViewScaffoldOptions();
        private string _createRawName = "Shop";
        private ViewScaffoldOptions _createResolved = new ViewScaffoldOptions();
        private string _createError;
        private List<string> _createFiles = s_NoStrings;
        private List<string> _createConflicts = s_NoStrings;
        private Vector2 _createScroll;

        public string Id => "core.ui";
        public string Title => "UI Views";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 32;
        public string BadgeText => _problemCount > 0 ? "WARN " + _problemCount : "";

        // ---------------------------------------------------------------- lifecycle

        public void OnEnable()
        {
            _mode = (Mode)Mathf.Clamp(EditorPrefs.GetInt(Prefs + "Mode", 0), 0, 2);
            _search = SessionState.GetString(Prefs + "Search", "");
            _problemsOnly = SessionState.GetBool(Prefs + "ProblemsOnly", false);
            _showDetail = EditorPrefs.GetBool(Prefs + "ShowDetail", true);
            _detailWidth = Mathf.Max(_split.MinRight, EditorPrefs.GetFloat(Prefs + "DetailWidth", 290f));
            _liveSplit.LeftWidth = EditorPrefs.GetFloat(Prefs + "LiveSplit", 440f);
            LoadCreatePrefs();

            RefreshCatalogList();
            RefreshSceneRoot();
            _catalog = LoadRememberedCatalog();

            EditorApplication.hierarchyChanged += RefreshSceneRoot;
            EditorApplication.projectChanged += OnProjectChanged;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            Undo.undoRedoPerformed += OnUndoRedo;

            RebuildRows();
            string lastResult = UIViewScaffolder.ConsumeLastResult();
            if (!string.IsNullOrEmpty(lastResult)) SetStatus(lastResult);
        }

        public void OnDisable()
        {
            EditorApplication.hierarchyChanged -= RefreshSceneRoot;
            EditorApplication.projectChanged -= OnProjectChanged;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            Undo.undoRedoPerformed -= OnUndoRedo;

            EditorPrefs.SetFloat(Prefs + "DetailWidth", _detailWidth);
            EditorPrefs.SetFloat(Prefs + "LiveSplit", _liveSplit.LeftWidth);
            DisposeDetailObject();
            _deferred = null;
            _liveUi = null;
        }

        public void OnInspectorUpdate()
        {
            // Keeps the history complete while another Hub tab is in front.
            if (Application.isPlaying) PollLive();
        }

        private void OnProjectChanged()
        {
            RefreshCatalogList();
            GameCoreEditorUI.Repaint();
        }

        private void OnUndoRedo()
        {
            UIViewScaffolder.MarkCatalogChanged(_catalog);
            GameCoreEditorUI.Repaint();
        }

        private void OnPlayModeChanged(PlayModeStateChange change)
        {
            _liveUi = null;
            _liveRows.Clear();
            _lastSnapshot.Clear();
            _liveLayerCache.Clear();
            if (change == PlayModeStateChange.EnteredPlayMode) _history.Clear();
            GameCoreEditorUI.Repaint();
        }

        private void RefreshSceneRoot()
        {
            _sceneRoot = Object.FindFirstObjectByType<GameCoreRoot>();
        }

        private void RefreshCatalogList()
        {
            _catalogs.Clear();
            foreach (string guid in AssetDatabase.FindAssets("t:UICatalogSO"))
            {
                var found = AssetDatabase.LoadAssetAtPath<UICatalogSO>(AssetDatabase.GUIDToAssetPath(guid));
                if (found != null) _catalogs.Add(found);
            }
            _catalogs.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));

            _catalogNames = new string[_catalogs.Count];
            for (int i = 0; i < _catalogs.Count; i++)
            {
                string name = _catalogs[i].name;
                for (int j = 0; j < i; j++)
                {
                    if (_catalogs[j].name != name) continue;
                    name += "  (" + Path.GetFileName(Path.GetDirectoryName(AssetDatabase.GetAssetPath(_catalogs[i]))) + ")";
                    break;
                }
                _catalogNames[i] = name;
            }
        }

        /// <summary>The catalog picked last time, else the one the open scene's GameCoreRoot uses, else the first one in the project.</summary>
        public static UICatalogSO LoadRememberedCatalog()
        {
            string guid = EditorPrefs.GetString(Prefs + "CatalogGuid", "");
            if (!string.IsNullOrEmpty(guid))
            {
                var remembered = AssetDatabase.LoadAssetAtPath<UICatalogSO>(AssetDatabase.GUIDToAssetPath(guid));
                if (remembered != null) return remembered;
            }

            var root = Object.FindFirstObjectByType<GameCoreRoot>();
            if (root != null && root.UICatalog != null) return root.UICatalog;

            string[] guids = AssetDatabase.FindAssets("t:UICatalogSO");
            return guids.Length > 0 ? AssetDatabase.LoadAssetAtPath<UICatalogSO>(AssetDatabase.GUIDToAssetPath(guids[0])) : null;
        }

        /// <summary>Switches the tool to another mode (used by the "Create View…" menu item).</summary>
        public void SetMode(Mode mode)
        {
            _mode = mode;
            EditorPrefs.SetInt(Prefs + "Mode", (int)mode);
            GameCoreEditorUI.Repaint();
        }

        private void SetCatalog(UICatalogSO catalog)
        {
            _catalog = catalog;
            _selectedIndex = -1;
            _layerFilter = FilterAll;
            string path = catalog != null ? AssetDatabase.GetAssetPath(catalog) : "";
            EditorPrefs.SetString(Prefs + "CatalogGuid", string.IsNullOrEmpty(path) ? "" : AssetDatabase.AssetPathToGUID(path));
            if (catalog != null && !_catalogs.Contains(catalog)) RefreshCatalogList();
            SetStatus(catalog != null ? "Catalog: " + path : "");
        }

        private void SetStatus(string text, MessageType type = MessageType.None)
        {
            _status = text ?? "";
            _statusType = type;
            GameCoreEditorUI.Repaint();
        }

        // ---------------------------------------------------------------- OnGUI

        public void OnGUI()
        {
            if (Event.current.type == EventType.Layout)
            {
                // Everything that decides how many controls are drawn is computed here, once per GUI cycle.
                RebuildRows();
                string finished = UIViewScaffolder.ConsumeLastResult(); // set when a "Create view" job completed after the reload
                if (!string.IsNullOrEmpty(finished)) SetStatus(finished);
                if (_mode == Mode.Live) PollLive();
                if (_mode == Mode.Create) RefreshCreatePreview();
            }

            DrawMainToolbar();
            DrawPendingJobBanner();

            switch (_mode)
            {
                case Mode.Live: DrawLive(); break;
                case Mode.Create: DrawCreate(); break;
                default: DrawCatalog(); break;
            }

            string left = !string.IsNullOrEmpty(_status) ? _status : (_firstProblem ?? "");
            MessageType type = !string.IsNullOrEmpty(_status) ? _statusType : (_firstProblem != null ? MessageType.Warning : MessageType.None);
            GameCoreEditorUI.StatusBar(left, _rows.Count + " views, " + _visible.Count + " shown, " + _problemCount + " problems", type);

            RunDeferred();
        }

        // State changes that alter the layout, dialogs and list edits run here, after every layout group is closed.
        private void RunDeferred()
        {
            Action action = _deferred;
            if (action == null) return;
            _deferred = null;
            try
            {
                action();
            }
            catch (ExitGUIException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                SetStatus(ex.Message, MessageType.Error);
            }
            GameCoreEditorUI.Repaint();
        }

        private void DrawMainToolbar()
        {
            GameCoreEditorUI.BeginToolbar();
            ModeToggle(Mode.Catalog, "Catalog", 60f);
            ModeToggle(Mode.Live, "Live", 42f);
            ModeToggle(Mode.Create, "Create View", 84f);
            GUILayout.Space(8f);

            int current = _catalog != null ? _catalogs.IndexOf(_catalog) : -1;
            float popupWidth = Mathf.Clamp(GameCoreEditorUI.PaneWidth * 0.22f, 90f, 180f);
            int picked = EditorGUILayout.Popup(current, _catalogNames, EditorStyles.toolbarPopup, GUILayout.Width(popupWidth));
            if (picked != current && picked >= 0 && picked < _catalogs.Count)
            {
                UICatalogSO chosen = _catalogs[picked];
                _deferred += () => SetCatalog(chosen);
            }

            var field = (UICatalogSO)EditorGUILayout.ObjectField(_catalog, typeof(UICatalogSO), false, GUILayout.MinWidth(70f), GUILayout.MaxWidth(180f));
            if (field != _catalog)
                _deferred += () => SetCatalog(field);

            if (GameCoreEditorUI.ToolbarButton("New…", 44f, "Create a new UICatalogSO asset"))
                _deferred += CreateCatalog;
            using (new EditorGUI.DisabledScope(_catalog == null))
            {
                if (GameCoreEditorUI.ToolbarButton("Ping", 38f, "Show the catalog asset in the Project window"))
                    EditorGUIUtility.PingObject(_catalog);
            }
            GUILayout.FlexibleSpace();
            GameCoreEditorUI.EndToolbar();
        }

        private void ModeToggle(Mode mode, string text, float width)
        {
            bool on = _mode == mode;
            if (GameCoreEditorUI.ToolbarToggle(on, text, width) && !on)
                _deferred += () => SetMode(mode);
        }

        private void DrawPendingJobBanner()
        {
            string text = UIViewScaffolder.DescribePendingJob();
            if (text == null) return;

            EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
            GUILayout.Label(text, GameCoreEditorUI.WrapMini, GUILayout.ExpandWidth(true));
            using (new EditorGUI.DisabledScope(EditorApplication.isCompiling))
            {
                if (GUILayout.Button(new GUIContent("Retry", "Build the prefab now"), EditorStyles.miniButton, GUILayout.Width(50f)))
                {
                    _deferred += () =>
                    {
                        if (UIViewScaffolder.TryFinishPendingJob()) SetStatus(UIViewScaffolder.ConsumeLastResult());
                        else SetStatus(UIViewScaffolder.DescribePendingJob(), MessageType.Warning);
                    };
                }
            }
            if (GUILayout.Button(new GUIContent("Cancel pending job", "Forget the prefab step. Scripts already written are kept."), EditorStyles.miniButton, GUILayout.Width(120f)))
            {
                _deferred += () =>
                {
                    UIViewScaffolder.CancelPendingJob();
                    SetStatus("Pending job cancelled. The generated scripts were kept.");
                };
            }
            EditorGUILayout.EndHorizontal();
        }

        // ---------------------------------------------------------------- catalog: data

        /// <summary>
        /// Problems per catalog entry (same indices as <c>catalog.Entries</c>; null where the entry is fine):
        /// no prefab and no key, a prefab without a view component, a view type listed twice.
        /// </summary>
        public static List<string>[] FindEntryProblems(UICatalogSO catalog)
        {
            if (catalog == null || catalog.Entries == null) return new List<string>[0];

            var result = new List<string>[catalog.Entries.Count];
            var seen = new HashSet<string>();
            for (int i = 0; i < catalog.Entries.Count; i++)
            {
                UIViewCatalogEntry entry = catalog.Entries[i];
                if (entry == null) continue;
                string label = string.IsNullOrEmpty(entry.ViewTypeName) ? "Entry #" + (i + 1) : "'" + entry.ViewTypeName + "'";

                if (entry.Prefab == null && string.IsNullOrEmpty(entry.AssetKey))
                    (result[i] ??= new List<string>(1)).Add(label + " has neither a prefab nor an asset key.");
                else if (entry.Prefab != null && entry.Prefab.GetComponent<UIViewBase>() == null)
                    (result[i] ??= new List<string>(1)).Add(label + ": prefab '" + entry.Prefab.name + "' has no UIViewBase component on its root.");

                if (!string.IsNullOrEmpty(entry.ViewTypeName) && !seen.Add(entry.ViewTypeName))
                    (result[i] ??= new List<string>(1)).Add("View " + label + " is listed more than once; only the last entry is used.");
            }
            return result;
        }

        /// <summary>Problems that make Open&lt;TView&gt;() fail: no prefab and no key, a prefab without a view component, a view listed twice.</summary>
        public static List<string> FindProblems(UICatalogSO catalog)
        {
            var problems = new List<string>();
            List<string>[] perEntry = FindEntryProblems(catalog);
            for (int i = 0; i < perEntry.Length; i++)
                if (perEntry[i] != null) problems.AddRange(perEntry[i]);
            return problems;
        }

        /// <summary>True when the entry can never be opened: null, no prefab and no key, or a prefab without a UIViewBase root.</summary>
        public static bool IsBrokenEntry(UIViewCatalogEntry entry)
        {
            if (entry == null) return true;
            if (entry.Prefab == null) return string.IsNullOrEmpty(entry.AssetKey);
            return entry.Prefab.GetComponent<UIViewBase>() == null;
        }

        /// <summary>Names of the serialized object-reference fields of <paramref name="view"/> that are empty (unassigned in the prefab).</summary>
        public static List<string> FindUnassignedReferences(Component view)
        {
            var result = new List<string>();
            if (view == null) return result;
            using (var so = new SerializedObject(view))
            {
                SerializedProperty it = so.GetIterator();
                bool enterChildren = true;
                while (it.NextVisible(enterChildren))
                {
                    enterChildren = false;
                    if (it.propertyType == SerializedPropertyType.ObjectReference && it.name != "m_Script" && it.objectReferenceValue == null)
                        result.Add(it.name);
                }
            }
            return result;
        }

        /// <summary>Finds a concrete class deriving from UIPresenterBase&lt;<paramref name="viewType"/>, *&gt;, or null.</summary>
        public static Type FindPresenterType(Type viewType)
        {
            if (viewType == null) return null;
            if (s_PresenterCache.TryGetValue(viewType, out Type cached)) return cached;

            Type found = null;
            foreach (Type candidate in TypeCache.GetTypesDerivedFrom<IUIPresenter>())
            {
                if (candidate.IsAbstract || candidate.IsGenericTypeDefinition) continue;
                for (Type b = candidate.BaseType; b != null && found == null; b = b.BaseType)
                {
                    if (b.IsGenericType && b.GetGenericTypeDefinition() == typeof(UIPresenterBase<,>) && b.GetGenericArguments()[0] == viewType)
                        found = candidate;
                }
                if (found != null) break;
            }
            s_PresenterCache[viewType] = found;
            return found;
        }

        /// <summary>The model type of a view: the argument of UIViewBase&lt;TModel&gt;, else the presenter's TModel, else null.</summary>
        public static Type FindModelType(Type viewType, Type presenterType)
        {
            for (Type b = viewType; b != null; b = b.BaseType)
                if (b.IsGenericType && b.GetGenericTypeDefinition() == typeof(UIViewBase<>)) return b.GetGenericArguments()[0];
            for (Type b = presenterType; b != null; b = b.BaseType)
                if (b.IsGenericType && b.GetGenericTypeDefinition() == typeof(UIPresenterBase<,>)) return b.GetGenericArguments()[1];
            return null;
        }

        /// <summary>Finds the script asset that declares <paramref name="type"/> (matched by class, then by file name), or null.</summary>
        public static MonoScript FindScriptForType(Type type)
        {
            if (type == null) return null;
            MonoScript byFileName = null;
            foreach (string guid in AssetDatabase.FindAssets(type.Name + " t:MonoScript"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
                if (script == null) continue;
                if (script.GetClass() == type) return script;
                if (byFileName == null && Path.GetFileNameWithoutExtension(path) == type.Name) byFileName = script;
            }
            return byFileName;
        }

        /// <summary>Every prefab under Assets whose root has a UIViewBase and that <paramref name="catalog"/> does not list.</summary>
        public static List<GameObject> FindViewPrefabsNotInCatalog(UICatalogSO catalog)
        {
            var result = new List<GameObject>();
            var listed = new HashSet<GameObject>();
            if (catalog != null && catalog.Entries != null)
                for (int i = 0; i < catalog.Entries.Count; i++)
                    if (catalog.Entries[i] != null && catalog.Entries[i].Prefab != null) listed.Add(catalog.Entries[i].Prefab);

            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" });
            try
            {
                for (int i = 0; i < guids.Length; i++)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                    if (guids.Length > 200 && (i & 31) == 0)
                        EditorUtility.DisplayProgressBar("Scanning prefabs for views", path, (float)i / guids.Length);
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                    if (prefab != null && !listed.Contains(prefab) && prefab.GetComponent<UIViewBase>() != null)
                        result.Add(prefab);
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            return result;
        }

        private void RebuildRows()
        {
            _rows.Clear();
            _visible.Clear();
            Array.Clear(_layerCounts, 0, _layerCounts.Length);
            _keyOnlyCount = 0;
            _problemCount = 0;
            _firstProblem = null;

            if (_catalog != null && _catalog.Entries != null)
            {
                List<string>[] problems = FindEntryProblems(_catalog);
                for (int i = 0; i < _catalog.Entries.Count; i++)
                {
                    UIViewCatalogEntry entry = _catalog.Entries[i];
                    if (entry == null) continue;

                    var row = new Row { Index = i, Entry = entry };
                    row.View = entry.Prefab != null ? entry.Prefab.GetComponent<UIViewBase>() : null;
                    row.PrefabName = entry.Prefab != null ? entry.Prefab.name : "";
                    row.TypeName = row.View != null ? row.View.GetType().Name : (entry.ViewTypeName ?? "");
                    if (row.View != null)
                    {
                        row.Layer = (int)row.View.Layer;
                        row.Backdrop = row.View.UseBackdrop;
                    }
                    if (row.Layer >= 0 && row.Layer < _layerCounts.Length) _layerCounts[row.Layer]++;
                    else { row.Layer = FilterKeyOnly; _keyOnlyCount++; }

                    if (i < problems.Length && problems[i] != null)
                    {
                        row.Problem = string.Join("\n", problems[i]);
                        _problemCount += problems[i].Count;
                        if (_firstProblem == null) _firstProblem = problems[i][0];
                    }
                    _rows.Add(row);

                    if (_layerFilter != FilterAll && row.Layer != _layerFilter) continue;
                    if (_problemsOnly && row.Problem == null) continue;
                    if (!GameCoreEditorUI.Matches(row.TypeName, _search) && !GameCoreEditorUI.Matches(row.PrefabName, _search) &&
                        !GameCoreEditorUI.Matches(entry.AssetKey, _search)) continue;
                    _visible.Add(row);
                }
                if (_sortColumn != 0) _visible.Sort(CompareRows);
            }

            _detailRow = null;
            for (int i = 0; i < _rows.Count; i++)
                if (_rows[i].Index == _selectedIndex) { _detailRow = _rows[i]; break; }
            _detailType = null;
            _detailPresenter = null;
            _detailModel = null;
            _detailUnassigned = s_NoStrings;
            if (_detailRow != null && _mode == Mode.Catalog && _showDetail)
            {
                _detailType = _detailRow.View != null ? _detailRow.View.GetType() : UIViewScaffolder.ResolveViewType(_detailRow.Entry.ViewTypeName);
                _detailPresenter = FindPresenterType(_detailType);
                _detailModel = FindModelType(_detailType, _detailPresenter);
                if (_detailRow.View != null) _detailUnassigned = FindUnassignedReferences(_detailRow.View);
            }
        }

        private int CompareRows(Row a, Row b)
        {
            int result = 0;
            switch (_sortColumn)
            {
                case 1: result = a.Layer.CompareTo(b.Layer); break;
                case 2: result = string.Compare(a.TypeName, b.TypeName, StringComparison.OrdinalIgnoreCase); break;
                case 3: result = string.Compare(a.PrefabName, b.PrefabName, StringComparison.OrdinalIgnoreCase); break;
                case 4: result = string.Compare(a.Entry.AssetKey ?? "", b.Entry.AssetKey ?? "", StringComparison.OrdinalIgnoreCase); break;
                case 5: result = a.Entry.PreloadOnInit.CompareTo(b.Entry.PreloadOnInit); break;
                case 6: result = a.Backdrop.CompareTo(b.Backdrop); break;
            }
            if (result == 0) return a.Index.CompareTo(b.Index);
            return _sortAscending ? result : -result;
        }

        // ---------------------------------------------------------------- catalog: GUI

        private void DrawCatalog()
        {
            GameCoreEditorUI.BeginToolbar();
            string search = GameCoreEditorUI.SearchField(_search, 100f);
            if (search != _search)
            {
                _search = search;
                SessionState.SetString(Prefs + "Search", _search);
            }
            bool problemsOnly = GameCoreEditorUI.ToolbarToggle(_problemsOnly, "Problems " + _problemCount, 0f, "Show only entries that have a problem");
            if (problemsOnly != _problemsOnly)
            {
                _problemsOnly = problemsOnly;
                SessionState.SetBool(Prefs + "ProblemsOnly", _problemsOnly);
            }
            bool showDetail = GameCoreEditorUI.ToolbarToggle(_showDetail, "Details", 56f, "Show the detail pane for the selected entry");
            if (showDetail != _showDetail)
            {
                _deferred += () =>
                {
                    _showDetail = showDetail;
                    EditorPrefs.SetBool(Prefs + "ShowDetail", showDetail);
                };
            }
            GameCoreEditorUI.EndToolbar();

            if (_catalog == null)
            {
                GameCoreEditorUI.EmptyStateFill(_catalogs.Count == 0
                    ? "This project has no UI catalog yet.\n\nClick \"New…\" in the toolbar to create a UICatalogSO, then assign it to GameCoreRoot > UI Catalog."
                    : "No UI catalog selected.\n\nPick one from the popup in the toolbar.");
                return;
            }

            float pane = GameCoreEditorUI.PaneWidth;
            float sidebar = pane < 700f ? 150f : 200f;
            float rest = Mathf.Max(100f, pane - sidebar - 1f);

            EditorGUILayout.BeginHorizontal(GUILayout.ExpandHeight(true));
            DrawSidebar(sidebar);
            Rect line = GUILayoutUtility.GetRect(1f, 1f, GUILayout.Width(1f), GUILayout.ExpandHeight(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(line, GameCoreEditorUI.Line);

            if (_showDetail)
            {
                // SplitState fixes the left pane; this tool wants the table to take the slack, so the width is derived from the detail pane.
                _split.LeftWidth = rest - _detailWidth - 1f;
                GameCoreEditorUI.BeginSplit(_split, rest);
                DrawTable(_split.LeftWidth);
                GameCoreEditorUI.SplitDivider(_split);
                if (_split.Dragging) _detailWidth = Mathf.Clamp(rest - _split.LeftWidth - 1f, _split.MinRight, Mathf.Max(_split.MinRight, rest - _split.MinLeft));
                DrawDetail();
                GameCoreEditorUI.EndSplit();
            }
            else
            {
                EditorGUILayout.BeginVertical(GUILayout.ExpandHeight(true));
                DrawTable(rest);
                EditorGUILayout.EndVertical();
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawSidebar(float width)
        {
            EditorGUILayout.BeginVertical(GUILayout.Width(width), GUILayout.ExpandHeight(true));
            _sidebarScroll = EditorGUILayout.BeginScrollView(_sidebarScroll, GUILayout.ExpandHeight(true));

            SidebarRow(0, "All", _rows.Count, FilterAll);
            for (int i = 0; i < s_Layers.Length; i++)
            {
                int value = (int)s_Layers[i];
                SidebarRow(i + 1, s_Layers[i].ToString(), value < _layerCounts.Length ? _layerCounts[value] : 0, value);
            }
            SidebarRow(s_Layers.Length + 1, "Key only", _keyOnlyCount, FilterKeyOnly);

            GUILayout.Space(6f);
            GameCoreEditorUI.HorizontalLine();
            GUILayout.Space(4f);
            DrawSceneNote();
            GUILayout.Space(6f);

            if (GUILayout.Button(new GUIContent("Add selected prefabs", "Adds the prefabs selected in the Project window whose root has a UIViewBase"), EditorStyles.miniButton))
            {
                GameObject[] selection = Selection.GetFiltered<GameObject>(SelectionMode.Assets);
                _deferred += () => AddPrefabs(selection, "Select view prefabs in the Project window first.");
            }

            var scanContent = new GUIContent("Scan project for views…", "Finds every prefab under Assets with a UIViewBase root that this catalog does not list");
            Rect scanRect = GUILayoutUtility.GetRect(scanContent, EditorStyles.miniButton);
            if (GUI.Button(scanRect, scanContent, EditorStyles.miniButton))
            {
                Rect screenRect = GUIUtility.GUIToScreenRect(scanRect);
                _deferred += () => ScanProject(screenRect);
            }

            if (GUILayout.Button(new GUIContent("Sort by layer then name", "Reorders the entries inside the catalog asset"), EditorStyles.miniButton))
                _deferred += SortCatalog;
            if (GUILayout.Button(new GUIContent("Remove broken entries…", "Removes entries without a prefab and key, and entries whose prefab has no view component"), EditorStyles.miniButton))
                _deferred += RemoveBrokenEntries;
            if (GUILayout.Button(new GUIContent("Clear all…", "Removes every entry from this catalog"), EditorStyles.miniButton))
                _deferred += ClearAll;

            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
        }

        private void SidebarRow(int index, string label, int count, int filter)
        {
            Rect rect = GameCoreEditorUI.Row(index, _layerFilter == filter, out bool clicked);
            Rect countRect = GameCoreEditorUI.TakeRight(ref rect, 40f);
            GUI.Label(rect, label, GameCoreEditorUI.RowLabel);
            GUI.Label(countRect, count.ToString(), GameCoreEditorUI.RowLabelRight);
            if (clicked)
            {
                _layerFilter = filter;
                GameCoreEditorUI.Repaint();
            }
        }

        private void DrawSceneNote()
        {
            if (_sceneRoot == null)
            {
                GUILayout.Label("The open scene has no GameCoreRoot.", GameCoreEditorUI.WrapMini);
                return;
            }

            UICatalogSO used = _sceneRoot.UICatalog;
            if (used == _catalog)
            {
                GUILayout.Label("This catalog is used by the open scene's GameCoreRoot.", GameCoreEditorUI.WrapMini);
            }
            else if (used == null)
            {
                GUILayout.Label("The scene's GameCoreRoot has no UI catalog.", GameCoreEditorUI.WrapMini);
                using (new EditorGUI.DisabledScope(Application.isPlaying))
                {
                    if (GUILayout.Button(new GUIContent("Assign this catalog", "Sets GameCoreRoot > UI Catalog in the open scene"), EditorStyles.miniButton))
                        _deferred += AssignCatalogToScene;
                }
            }
            else
            {
                GUILayout.Label("The open scene uses: " + used.name, GameCoreEditorUI.WrapMini);
                if (GUILayout.Button(new GUIContent("Select", "Switch to the catalog the scene uses"), EditorStyles.miniButton))
                    _deferred += () => SetCatalog(used);
            }
        }

        private static Cols Slice(Rect rect, float tableWidth)
        {
            var c = new Cols();
            c.Remove = GameCoreEditorUI.TakeRight(ref rect, 22f);
            c.Problem = GameCoreEditorUI.TakeRight(ref rect, 22f);
            c.ShowBackdrop = tableWidth >= 480f;
            c.ShowPreload = tableWidth >= 330f;
            c.ShowKey = tableWidth >= 600f;
            c.ShowPrefab = tableWidth >= 410f;
            if (c.ShowBackdrop) c.Backdrop = GameCoreEditorUI.TakeRight(ref rect, 66f);
            if (c.ShowPreload) c.Preload = GameCoreEditorUI.TakeRight(ref rect, 60f);
            if (c.ShowKey) c.Key = GameCoreEditorUI.TakeRight(ref rect, 120f);
            if (c.ShowPrefab) c.Prefab = GameCoreEditorUI.TakeRight(ref rect, 140f);
            c.Layer = GameCoreEditorUI.TakeLeft(ref rect, 88f);
            c.View = rect;
            return c;
        }

        private void SortHeader(Rect rect, string text, int column)
        {
            if (!GameCoreEditorUI.SortHeader(rect, text, _sortColumn == column, _sortAscending)) return;
            // first click ascending, second descending, third back to the catalog order
            if (_sortColumn != column) { _sortColumn = column; _sortAscending = true; }
            else if (_sortAscending) _sortAscending = false;
            else { _sortColumn = 0; _sortAscending = true; }
            GameCoreEditorUI.Repaint();
        }

        private static Rect PlainRow(int index, bool selected)
        {
            // Like GameCoreEditorUI.Row, but it leaves mouse events for the controls drawn inside the row.
            Rect rect = GUILayoutUtility.GetRect(10f, GameCoreEditorUI.RowHeight, GUILayout.ExpandWidth(true));
            Event e = Event.current;
            if (e.type == EventType.Repaint)
            {
                if (selected) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowSelected);
                else if (rect.Contains(e.mousePosition)) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowHover);
                else if ((index & 1) == 1) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowZebra);
            }
            return rect;
        }

        private void DrawTable(float width)
        {
            Rect header = GameCoreEditorUI.HeaderRow();
            GameCoreEditorUI.TakeRight(ref header, GUI.skin.verticalScrollbar.fixedWidth);
            Cols h = Slice(header, width);
            SortHeader(h.Layer, "Layer", 1);
            SortHeader(h.View, "View type", 2);
            if (h.ShowPrefab) SortHeader(h.Prefab, "Prefab", 3);
            if (h.ShowKey) SortHeader(h.Key, "Asset key", 4);
            if (h.ShowPreload) SortHeader(h.Preload, "Preload", 5);
            if (h.ShowBackdrop) SortHeader(h.Backdrop, "Backdrop", 6);

            _tableScroll = EditorGUILayout.BeginScrollView(_tableScroll, GUILayout.ExpandHeight(true));
            if (_visible.Count == 0)
            {
                GUILayout.Label(_rows.Count == 0
                    ? "This catalog is empty.\n\nDrag view prefabs here from the Project window, or use \"Scan project for views…\" on the left."
                    : "No entry matches the current filter.", GameCoreEditorUI.EmptyState);
            }
            for (int i = 0; i < _visible.Count; i++)
                DrawTableRow(i, _visible[i], width);
            EditorGUILayout.EndScrollView();
            HandlePrefabDrop(GUILayoutUtility.GetLastRect());
        }

        private void DrawTableRow(int visibleIndex, Row row, float tableWidth)
        {
            UIViewCatalogEntry entry = row.Entry;
            Rect rect = PlainRow(visibleIndex, row.Index == _selectedIndex);
            Event e = Event.current;
            bool inside = rect.Contains(e.mousePosition);
            int index = row.Index;

            // Select on any press inside the row, without taking the event away from the controls.
            if (e.type == EventType.MouseDown && inside && row.Index != _selectedIndex)
                _deferred += () => _selectedIndex = index;

            Cols c = Slice(rect, tableWidth);

            if (row.View != null)
            {
                EditorGUI.BeginChangeCheck();
                var layer = (UILayer)EditorGUI.EnumPopup(GameCoreEditorUI.Inset(c.Layer, 2f, 2f), row.View.Layer);
                if (EditorGUI.EndChangeCheck())
                {
                    UIViewScaffolder.WriteViewSetting(row.View, "_layer", p => p.intValue = (int)layer);
                    SetStatus(row.TypeName + " moved to layer " + layer + ".");
                }
            }
            else
            {
                GUI.Label(c.Layer, entry.Prefab == null ? "Key only" : "—", GameCoreEditorUI.RowLabelMuted);
            }

            GUI.Label(c.View, new GUIContent(string.IsNullOrEmpty(row.TypeName) ? "(unknown view)" : row.TypeName, "Double-click to open the view script"), GameCoreEditorUI.RowLabel);

            if (c.ShowPrefab)
            {
                EditorGUI.BeginChangeCheck();
                var prefab = (GameObject)EditorGUI.ObjectField(GameCoreEditorUI.Inset(c.Prefab, 2f, 2f), entry.Prefab, typeof(GameObject), false);
                if (EditorGUI.EndChangeCheck()) SetEntryPrefab(entry, prefab);
            }

            if (c.ShowKey)
            {
                EditorGUI.BeginChangeCheck();
                string key = EditorGUI.DelayedTextField(GameCoreEditorUI.Inset(c.Key, 2f, 2f), entry.AssetKey ?? "");
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_catalog, "Change UI asset key");
                    entry.AssetKey = key.Trim();
                    UIViewScaffolder.MarkCatalogChanged(_catalog);
                }
            }

            if (c.ShowPreload)
            {
                EditorGUI.BeginChangeCheck();
                bool preload = EditorGUI.Toggle(CenterToggle(c.Preload), entry.PreloadOnInit);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_catalog, "Change UI preload");
                    entry.PreloadOnInit = preload;
                    UIViewScaffolder.MarkCatalogChanged(_catalog);
                }
            }

            if (c.ShowBackdrop && row.View != null)
            {
                EditorGUI.BeginChangeCheck();
                bool backdrop = EditorGUI.Toggle(CenterToggle(c.Backdrop), row.Backdrop);
                if (EditorGUI.EndChangeCheck())
                {
                    UIViewScaffolder.WriteViewSetting(row.View, "_useBackdrop", p => p.boolValue = backdrop);
                    SetStatus(row.TypeName + ": backdrop " + (backdrop ? "on" : "off") + ".");
                }
            }

            if (row.Problem != null)
            {
                if (s_WarnIcon == null) s_WarnIcon = EditorGUIUtility.IconContent("console.warnicon.sml").image;
                GUI.Label(GameCoreEditorUI.Inset(c.Problem, 2f, 2f), new GUIContent(s_WarnIcon, row.Problem));
            }

            if (GUI.Button(GameCoreEditorUI.Inset(c.Remove, 1f, 2f), new GUIContent("✕", "Remove this entry from the catalog"), EditorStyles.miniButton))
                _deferred += () => RemoveEntry(index);

            if (e.type == EventType.MouseDown && e.button == 0 && inside)
            {
                if (e.clickCount == 2) OpenViewScript(row.View, row.TypeName);
                GUI.FocusControl(null);
                e.Use();
            }
            if (GameCoreEditorUI.RowContextClick(rect)) ShowRowMenu(row);
        }

        private static Rect CenterToggle(Rect cell)
        {
            return new Rect(cell.x + 6f, cell.y + (cell.height - 16f) * 0.5f, 16f, 16f);
        }

        private void HandlePrefabDrop(Rect area)
        {
            Event e = Event.current;
            if ((e.type != EventType.DragUpdated && e.type != EventType.DragPerform) || !area.Contains(e.mousePosition)) return;

            var dropped = new List<GameObject>();
            Object[] references = DragAndDrop.objectReferences;
            for (int i = 0; i < references.Length; i++)
                if (references[i] is GameObject go && EditorUtility.IsPersistent(go)) dropped.Add(go);
            if (dropped.Count == 0) return;

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                _deferred += () => AddPrefabs(dropped, "Nothing to add.");
            }
            e.Use();
        }

        private void ShowRowMenu(Row row)
        {
            int index = row.Index;
            UIViewCatalogEntry entry = row.Entry;
            UIViewBase view = row.View;
            string typeName = row.TypeName;
            Type viewType = view != null ? view.GetType() : UIViewScaffolder.ResolveViewType(entry.ViewTypeName);
            Type presenter = FindPresenterType(viewType);

            var menu = new GenericMenu();
            AddMenuItem(menu, "Open prefab", entry.Prefab != null, () => AssetDatabase.OpenAsset(entry.Prefab));
            AddMenuItem(menu, "Open view script", viewType != null, () => OpenViewScript(view, typeName));
            AddMenuItem(menu, "Open presenter script", presenter != null, () => OpenTypeScript(presenter));
            AddMenuItem(menu, "Ping prefab", entry.Prefab != null, () => EditorGUIUtility.PingObject(entry.Prefab));
            menu.AddSeparator("");
            AddMenuItem(menu, "Copy Core.UI.Open<" + typeName + ">() snippet", !string.IsNullOrEmpty(typeName), () => CopySnippet(typeName));
            AddMenuItem(menu, "Duplicate entry", true, () => DuplicateEntry(index));
            menu.AddSeparator("");
            AddMenuItem(menu, "Remove…", true, () => RemoveEntry(index));
            menu.ShowAsContext();
        }

        private static void AddMenuItem(GenericMenu menu, string text, bool enabled, GenericMenu.MenuFunction action)
        {
            if (enabled) menu.AddItem(new GUIContent(text), false, action);
            else menu.AddDisabledItem(new GUIContent(text));
        }

        private void DrawDetail()
        {
            Row row = _detailRow;
            if (row == null)
            {
                GameCoreEditorUI.EmptyStateFill("Select an entry to see its prefab, classes, view settings and unassigned references.");
                return;
            }

            UIViewCatalogEntry entry = row.Entry;
            _detailScroll = EditorGUILayout.BeginScrollView(_detailScroll, GUILayout.ExpandHeight(true));
            GUILayout.Space(4f);

            EditorGUILayout.BeginHorizontal();
            Rect previewRect = GUILayoutUtility.GetRect(84f, 84f, GUILayout.Width(84f));
            if (entry.Prefab != null)
            {
                Texture preview = AssetPreview.GetAssetPreview(entry.Prefab);
                if (preview == null)
                {
                    preview = AssetPreview.GetMiniThumbnail(entry.Prefab);
                    if (AssetPreview.IsLoadingAssetPreviews()) GameCoreEditorUI.Repaint();
                }
                if (preview != null && Event.current.type == EventType.Repaint)
                    GUI.DrawTexture(previewRect, preview, ScaleMode.ScaleToFit);
            }
            EditorGUILayout.BeginVertical();
            GUILayout.Label(string.IsNullOrEmpty(row.TypeName) ? "(unknown view)" : row.TypeName, GameCoreEditorUI.Title);
            GUILayout.Label(entry.Prefab != null ? AssetDatabase.GetAssetPath(entry.Prefab) : "No prefab: loaded by asset key '" + entry.AssetKey + "'", GameCoreEditorUI.WrapMini);
            if (row.Problem != null)
            {
                Color previous = GUI.contentColor;
                GUI.contentColor = GameCoreEditorUI.Warn;
                GUILayout.Label(row.Problem, GameCoreEditorUI.WrapMini);
                GUI.contentColor = previous;
            }
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(4f);
            Type type = _detailType;
            GameCoreEditorUI.Field("Class", type != null ? type.Name : "(type not found in this project)");
            GameCoreEditorUI.Field("Namespace", type != null ? (string.IsNullOrEmpty(type.Namespace) ? "(global)" : type.Namespace) : "");
            GameCoreEditorUI.Field("Assembly", type != null ? type.Assembly.GetName().Name : "");
            GameCoreEditorUI.Field("Presenter", _detailPresenter != null ? _detailPresenter.Name : "(none found)");
            GameCoreEditorUI.Field("Model", _detailModel != null ? _detailModel.Name : "(none)");

            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(entry.Prefab == null))
            {
                if (GUILayout.Button(new GUIContent("Prefab", "Open the prefab"), EditorStyles.miniButtonLeft)) AssetDatabase.OpenAsset(entry.Prefab);
            }
            using (new EditorGUI.DisabledScope(type == null))
            {
                if (GUILayout.Button(new GUIContent("View", "Open the view script"), EditorStyles.miniButtonMid)) OpenViewScript(row.View, row.TypeName);
            }
            using (new EditorGUI.DisabledScope(_detailPresenter == null))
            {
                if (GUILayout.Button(new GUIContent("Presenter", _detailPresenter == null ? "No class derives from UIPresenterBase<" + row.TypeName + ", ...>" : "Open the presenter script"), EditorStyles.miniButtonMid))
                    OpenTypeScript(_detailPresenter);
            }
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(row.TypeName)))
            {
                if (GUILayout.Button(new GUIContent("Copy Open", "Copy Core.UI.Open<" + row.TypeName + ">();"), EditorStyles.miniButtonRight)) CopySnippet(row.TypeName);
            }
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(8f);
            GUILayout.Label("View settings (stored on the prefab)", EditorStyles.boldLabel);
            if (row.View != null && EnsureDetailObject(row.View))
                DrawViewSettings(row.View);
            else
                GUILayout.Label("Assign a prefab with a UIViewBase root to edit layer, close policy and backdrop.", GameCoreEditorUI.WrapMini);

            GUILayout.Space(8f);
            GUILayout.Label("Unassigned references (" + _detailUnassigned.Count + ")", EditorStyles.boldLabel);
            if (row.View == null)
                GUILayout.Label("No view component to inspect.", GameCoreEditorUI.WrapMini);
            else if (_detailUnassigned.Count == 0)
                GUILayout.Label("Every object reference on the view is assigned.", GameCoreEditorUI.WrapMini);
            for (int i = 0; i < _detailUnassigned.Count; i++)
            {
                Rect line = GUILayoutUtility.GetRect(10f, 18f, GUILayout.ExpandWidth(true));
                GameCoreEditorUI.Pill(GameCoreEditorUI.TakeLeft(ref line, 44f), "NULL", GameCoreEditorUI.Warn);
                GUI.Label(line, _detailUnassigned[i], GameCoreEditorUI.RowLabel);
            }

            GUILayout.Space(6f);
            EditorGUILayout.EndScrollView();
        }

        private bool EnsureDetailObject(UIViewBase view)
        {
            if (_detailObject != null && _detailObject.targetObject == view) return true;
            DisposeDetailObject();
            if (view == null) return false;
            _detailObject = new SerializedObject(view);
            return true;
        }

        private void DisposeDetailObject()
        {
            if (_detailObject == null) return;
            _detailObject.Dispose();
            _detailObject = null;
        }

        private void DrawViewSettings(UIViewBase view)
        {
            _detailObject.UpdateIfRequiredOrScript();
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 128f;

            EditorGUI.BeginChangeCheck();
            SettingField("_layer", "Layer");
            SettingField("_closePolicy", "Close policy");
            SettingField("_isSceneBound", "Scene bound");
            SerializedProperty backdrop = SettingField("_useBackdrop", "Backdrop");
            bool discrete = EditorGUI.EndChangeCheck();

            bool colour;
            using (new EditorGUI.DisabledScope(backdrop != null && !backdrop.boolValue))
            {
                EditorGUI.BeginChangeCheck();
                SettingField("_closeOnBackdropClick", "Close on backdrop click");
                discrete |= EditorGUI.EndChangeCheck();

                EditorGUI.BeginChangeCheck();
                SettingField("_backdropColor", "Backdrop colour");
                colour = EditorGUI.EndChangeCheck();
            }
            EditorGUIUtility.labelWidth = labelWidth;

            if (discrete || colour)
            {
                _detailObject.ApplyModifiedProperties();
                // Dragging in the colour picker changes the value every frame; only discrete edits rewrite the prefab file at once.
                UIViewScaffolder.SaveViewAsset(view, discrete);
            }
        }

        private SerializedProperty SettingField(string propertyName, string label)
        {
            SerializedProperty property = _detailObject.FindProperty(propertyName);
            if (property != null) EditorGUILayout.PropertyField(property, new GUIContent(label));
            else EditorGUILayout.LabelField(label, "(field " + propertyName + " not found)");
            return property;
        }

        // ---------------------------------------------------------------- catalog: actions

        private void CreateCatalog()
        {
            string path = EditorUtility.SaveFilePanelInProject("Create UI Catalog", "UICatalogSO", "asset", "Where should the UI catalog be saved?");
            if (string.IsNullOrEmpty(path)) return;
            var asset = ScriptableObject.CreateInstance<UICatalogSO>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            RefreshCatalogList();
            SetCatalog(asset);
            EditorGUIUtility.PingObject(asset);
        }

        private void AssignCatalogToScene()
        {
            if (_sceneRoot == null || _catalog == null) return;
            using (var so = new SerializedObject(_sceneRoot))
            {
                SerializedProperty property = so.FindProperty("_uiCatalog");
                if (property == null) return;
                property.objectReferenceValue = _catalog;
                so.ApplyModifiedProperties();
            }
            SetStatus("GameCoreRoot in the open scene now uses '" + _catalog.name + "'. Save the scene to keep it.");
        }

        private void AddPrefabs(IList<GameObject> prefabs, string nothingMessage)
        {
            if (_catalog == null) return;
            var skipped = new List<string>();
            int added = UIViewScaffolder.AddPrefabsToCatalog(_catalog, prefabs, skipped);
            if (added > 0) AssetDatabase.SaveAssetIfDirty(_catalog);

            string text = added > 0 ? "Added " + added + " view" + (added == 1 ? "" : "s") + "." : nothingMessage;
            if (skipped.Count > 0) text += " Skipped: " + string.Join(", ", skipped) + ".";
            SetStatus(text, added == 0 || skipped.Count > 0 ? MessageType.Warning : MessageType.None);
        }

        private void ScanProject(Rect buttonScreenRect)
        {
            if (_catalog == null) return;
            List<GameObject> found = FindViewPrefabsNotInCatalog(_catalog);
            if (found.Count == 0)
            {
                SetStatus("Scan finished: every view prefab under Assets is already in '" + _catalog.name + "'.");
                return;
            }
            SetStatus("Scan finished: " + found.Count + " view prefab" + (found.Count == 1 ? " is" : "s are") + " not in the catalog.");
            PopupWindow.Show(GUIUtility.ScreenToGUIRect(buttonScreenRect), new ScanPopup(this, found));
        }

        private void SetEntryPrefab(UIViewCatalogEntry entry, GameObject prefab)
        {
            UIViewBase view = prefab != null ? prefab.GetComponent<UIViewBase>() : null;
            if (prefab != null && view == null)
            {
                SetStatus("'" + prefab.name + "' has no UIViewBase component on its root; it was not assigned.", MessageType.Warning);
                return;
            }

            Undo.RecordObject(_catalog, "Change UI view prefab");
            entry.Prefab = prefab;
            if (view != null)
            {
                entry.ViewTypeName = view.GetType().Name;
                if (string.IsNullOrEmpty(entry.AssetKey)) entry.AssetKey = entry.ViewTypeName;
            }
            UIViewScaffolder.MarkCatalogChanged(_catalog);
            SetStatus(prefab != null ? "Prefab of " + entry.ViewTypeName + " set to '" + prefab.name + "'." : "Prefab cleared; the entry now loads by asset key.");
        }

        private void RemoveEntry(int index)
        {
            if (_catalog == null || index < 0 || index >= _catalog.Entries.Count) return;
            UIViewCatalogEntry entry = _catalog.Entries[index];
            string name = entry != null && !string.IsNullOrEmpty(entry.ViewTypeName) ? "'" + entry.ViewTypeName + "'" : "entry #" + (index + 1);
            if (!EditorUtility.DisplayDialog("Remove catalog entry",
                    "Remove " + name + " from '" + _catalog.name + "'?\n\nOnly the catalog entry is removed (its asset key and preload flag are lost). " +
                    "The prefab and scripts stay in the project, but Core.UI.Open will no longer find this view.", "Remove", "Cancel"))
                return;

            Undo.RecordObject(_catalog, "Remove UI view entry");
            _catalog.Entries.RemoveAt(index);
            UIViewScaffolder.MarkCatalogChanged(_catalog);
            if (_selectedIndex == index) _selectedIndex = -1;
            else if (_selectedIndex > index) _selectedIndex--;
            SetStatus("Removed " + name + ". Undo restores it.");
        }

        private void DuplicateEntry(int index)
        {
            if (_catalog == null || index < 0 || index >= _catalog.Entries.Count || _catalog.Entries[index] == null) return;
            UIViewCatalogEntry source = _catalog.Entries[index];
            Undo.RecordObject(_catalog, "Duplicate UI view entry");
            _catalog.Entries.Insert(index + 1, new UIViewCatalogEntry
            {
                ViewTypeName = source.ViewTypeName,
                AssetKey = source.AssetKey,
                Prefab = source.Prefab,
                PreloadOnInit = source.PreloadOnInit
            });
            UIViewScaffolder.MarkCatalogChanged(_catalog);
            _selectedIndex = index + 1;
            SetStatus("Duplicated the entry. Give the copy another prefab: a view type can only be listed once.", MessageType.Warning);
            GameCoreEditorUI.Repaint();
        }

        private void SortCatalog()
        {
            if (_catalog == null || _catalog.Entries == null || _catalog.Entries.Count < 2) return;
            var entries = new List<UIViewCatalogEntry>(_catalog.Entries);
            var order = new Dictionary<UIViewCatalogEntry, int>();
            for (int i = 0; i < entries.Count; i++)
                if (entries[i] != null) order[entries[i]] = i;

            entries.RemoveAll(e => e == null);
            entries.Sort((a, b) =>
            {
                int result = EntryLayer(a).CompareTo(EntryLayer(b));
                if (result == 0) result = string.Compare(a.ViewTypeName ?? "", b.ViewTypeName ?? "", StringComparison.OrdinalIgnoreCase);
                return result != 0 ? result : order[a].CompareTo(order[b]);
            });

            Undo.RecordObject(_catalog, "Sort UI catalog");
            _catalog.Entries.Clear();
            _catalog.Entries.AddRange(entries);
            UIViewScaffolder.MarkCatalogChanged(_catalog);
            _selectedIndex = -1;
            _sortColumn = 0;
            SetStatus("Catalog sorted by layer, then view name.");
        }

        private static int EntryLayer(UIViewCatalogEntry entry)
        {
            UIViewBase view = entry.Prefab != null ? entry.Prefab.GetComponent<UIViewBase>() : null;
            return view != null ? (int)view.Layer : int.MaxValue;
        }

        private void RemoveBrokenEntries()
        {
            if (_catalog == null || _catalog.Entries == null) return;
            int broken = 0;
            for (int i = 0; i < _catalog.Entries.Count; i++)
                if (IsBrokenEntry(_catalog.Entries[i])) broken++;
            if (broken == 0)
            {
                SetStatus("No broken entries: every entry has a view prefab or an asset key.");
                return;
            }
            if (!EditorUtility.DisplayDialog("Remove broken entries",
                    "Remove " + broken + " entr" + (broken == 1 ? "y" : "ies") + " from '" + _catalog.name + "'?\n\n" +
                    "These entries have no prefab and no asset key, or their prefab has no UIViewBase on its root. " +
                    "Their catalog rows are lost; no asset is deleted.", "Remove " + broken, "Cancel"))
                return;

            Undo.RecordObject(_catalog, "Remove broken UI entries");
            _catalog.Entries.RemoveAll(IsBrokenEntry);
            UIViewScaffolder.MarkCatalogChanged(_catalog);
            _selectedIndex = -1;
            SetStatus("Removed " + broken + " broken entr" + (broken == 1 ? "y" : "ies") + ". Undo restores them.");
        }

        private void ClearAll()
        {
            if (_catalog == null || _catalog.Entries == null || _catalog.Entries.Count == 0) return;
            int count = _catalog.Entries.Count;
            if (!EditorUtility.DisplayDialog("Clear UI catalog",
                    "Remove all " + count + " entries from '" + _catalog.name + "'?\n\nEvery view mapping, asset key and preload flag in this catalog is lost. " +
                    "Prefabs and scripts are not deleted.", "Clear all", "Cancel"))
                return;

            Undo.RecordObject(_catalog, "Clear UI catalog");
            _catalog.Entries.Clear();
            UIViewScaffolder.MarkCatalogChanged(_catalog);
            _selectedIndex = -1;
            SetStatus("Catalog cleared (" + count + " entries). Undo restores them.");
        }

        private void OpenViewScript(UIViewBase view, string typeName)
        {
            MonoScript script = view != null ? MonoScript.FromMonoBehaviour(view) : FindScriptForType(UIViewScaffolder.ResolveViewType(typeName));
            if (script != null) AssetDatabase.OpenAsset(script);
            else SetStatus("No script found for '" + typeName + "'.", MessageType.Warning);
        }

        private void OpenTypeScript(Type type)
        {
            MonoScript script = FindScriptForType(type);
            if (script != null) AssetDatabase.OpenAsset(script);
            else SetStatus("No script file named " + (type != null ? type.Name : "?") + ".cs was found.", MessageType.Warning);
        }

        private void CopySnippet(string typeName)
        {
            EditorGUIUtility.systemCopyBuffer = "Core.UI.Open<" + typeName + ">();";
            SetStatus("Copied: Core.UI.Open<" + typeName + ">();");
        }

        /// <summary>Checklist of the view prefabs a project scan found outside the catalog.</summary>
        private sealed class ScanPopup : PopupWindowContent
        {
            private readonly UIDashboardTab _owner;
            private readonly List<GameObject> _found;
            private readonly bool[] _checked;
            private readonly string[] _layers;
            private Vector2 _scroll;

            public ScanPopup(UIDashboardTab owner, List<GameObject> found)
            {
                _owner = owner;
                _found = found;
                _checked = new bool[found.Count];
                _layers = new string[found.Count];
                for (int i = 0; i < found.Count; i++)
                {
                    _checked[i] = true;
                    UIViewBase view = found[i] != null ? found[i].GetComponent<UIViewBase>() : null;
                    _layers[i] = view != null ? view.Layer.ToString() : "";
                }
            }

            public override Vector2 GetWindowSize() => new Vector2(400f, Mathf.Clamp(74f + _found.Count * 21f, 150f, 440f));

            public override void OnGUI(Rect rect)
            {
                GUILayout.Label(_found.Count + " view prefab" + (_found.Count == 1 ? "" : "s") + " not in the catalog", EditorStyles.boldLabel);
                _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
                int selected = 0;
                for (int i = 0; i < _found.Count; i++)
                {
                    GameObject prefab = _found[i];
                    EditorGUILayout.BeginHorizontal();
                    _checked[i] = EditorGUILayout.ToggleLeft(new GUIContent(prefab != null ? prefab.name : "(deleted)", prefab != null ? AssetDatabase.GetAssetPath(prefab) : ""), _checked[i], GUILayout.MinWidth(120f));
                    GUILayout.Label(_layers[i], GameCoreEditorUI.RowLabelMuted, GUILayout.Width(80f));
                    if (GUILayout.Button("Ping", EditorStyles.miniButton, GUILayout.Width(40f))) EditorGUIUtility.PingObject(prefab);
                    EditorGUILayout.EndHorizontal();
                    if (_checked[i]) selected++;
                }
                EditorGUILayout.EndScrollView();

                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("All", EditorStyles.miniButtonLeft, GUILayout.Width(44f))) SetAll(true);
                if (GUILayout.Button("None", EditorStyles.miniButtonRight, GUILayout.Width(44f))) SetAll(false);
                GUILayout.FlexibleSpace();
                bool add;
                using (new EditorGUI.DisabledScope(selected == 0))
                    add = GUILayout.Button("Add checked (" + selected + ")", GUILayout.Width(130f));
                EditorGUILayout.EndHorizontal();

                if (!add) return;
                var picked = new List<GameObject>();
                for (int i = 0; i < _found.Count; i++)
                    if (_checked[i] && _found[i] != null) picked.Add(_found[i]);
                _owner.AddPrefabs(picked, "Nothing to add.");
                editorWindow.Close();
                GUIUtility.ExitGUI();
            }

            private void SetAll(bool value)
            {
                for (int i = 0; i < _checked.Length; i++) _checked[i] = value;
            }
        }

        // ---------------------------------------------------------------- live

        private void PollLive()
        {
            _liveUi = null;
            _liveMessage = null;
            _liveRows.Clear();

            if (!Application.isPlaying)
            {
                _liveMessage = "Live view control works in Play Mode.\n\nEnter Play Mode to open and close views, watch the popup queue and follow the open / close history.";
                return;
            }

            ServiceContainer root = GameCoreContext.RootContainer;
            if (root == null)
            {
                _liveMessage = "GameCore has not booted yet.\n\nThe scene needs a GameCoreRoot with an AppBootstrapper (menu: GameCore > Quick Setup Scene).";
                return;
            }

            IUIService service = null;
            try { root.TryResolve(out service); }
            catch (Exception) { service = null; }
            if (service == null)
            {
                _liveMessage = "The UI module is not installed.\n\nEnable \"UI\" on the GameCoreRoot in the scene.";
                return;
            }

            var ui = service as UIService;
            if (ui == null)
            {
                _liveMessage = "IUIService is implemented by " + service.GetType().Name + ".\n\nThis tool can only inspect the built-in GameCore.UI.UIService.";
                return;
            }
            _liveUi = ui;

            IReadOnlyDictionary<Type, bool> snapshot = ui.GetOpenViewsSnapshot();
            foreach (KeyValuePair<Type, bool> kv in snapshot)
            {
                if (!_lastSnapshot.TryGetValue(kv.Key, out bool wasOpen)) AddHistory(kv.Value ? "OPEN" : "CREATED", kv.Key);
                else if (wasOpen != kv.Value) AddHistory(kv.Value ? "OPEN" : "CLOSE", kv.Key);
            }
            foreach (KeyValuePair<Type, bool> kv in _lastSnapshot)
                if (!snapshot.ContainsKey(kv.Key)) AddHistory("DESTROYED", kv.Key);
            _lastSnapshot.Clear();
            foreach (KeyValuePair<Type, bool> kv in snapshot) _lastSnapshot[kv.Key] = kv.Value;

            var listed = new HashSet<Type>();
            if (_catalog != null && _catalog.Entries != null)
            {
                for (int i = 0; i < _catalog.Entries.Count; i++)
                {
                    UIViewCatalogEntry entry = _catalog.Entries[i];
                    if (entry == null) continue;
                    UIViewBase prefabView = entry.Prefab != null ? entry.Prefab.GetComponent<UIViewBase>() : null;
                    Type type = prefabView != null ? prefabView.GetType() : UIViewScaffolder.ResolveViewType(entry.ViewTypeName);
                    if (type == null || !listed.Add(type)) continue;
                    AddLiveRow(type, snapshot, prefabView != null ? prefabView.Layer.ToString() : null);
                }
            }
            foreach (KeyValuePair<Type, bool> kv in snapshot)
                if (listed.Add(kv.Key)) AddLiveRow(kv.Key, snapshot, null);
        }

        private void AddLiveRow(Type type, IReadOnlyDictionary<Type, bool> snapshot, string layer)
        {
            bool created = snapshot.TryGetValue(type, out bool open);
            if (layer == null && !_liveLayerCache.TryGetValue(type, out layer))
            {
                layer = "";
                if (created && FindLiveInstance(type) is IUIView instance)
                {
                    layer = instance.Layer.ToString();
                    _liveLayerCache[type] = layer;
                }
            }
            _liveRows.Add(new LiveRow { Type = type, State = !created ? 0 : (open ? 2 : 1), Layer = layer });
        }

        private void AddHistory(string what, Type type)
        {
            _history.Insert(0, Time.unscaledTime.ToString("0.0") + "s   " + what + "   " + type.Name);
            if (_history.Count > HistoryLimit) _history.RemoveRange(HistoryLimit, _history.Count - HistoryLimit);
        }

        private static Object FindLiveInstance(Type type)
        {
            Object[] found = Object.FindObjectsByType(type, FindObjectsInactive.Include, FindObjectsSortMode.None);
            return found.Length > 0 ? found[0] : null;
        }

        /// <summary>
        /// Calls the generic <c>UIService.Open&lt;TView&gt;()</c> or <c>Close&lt;TView&gt;()</c> for a view type only known at runtime.
        /// Returns false with the reason when the call could not be made.
        /// </summary>
        public static bool InvokeViewMethod(UIService ui, string methodName, Type viewType, out string error)
        {
            error = null;
            if (ui == null || viewType == null)
            {
                error = "No UI service or view type.";
                return false;
            }
            try
            {
                foreach (MethodInfo method in typeof(UIService).GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (method.Name != methodName || !method.IsGenericMethodDefinition || method.GetGenericArguments().Length != 1) continue;
                    // Open<TView>(object model = null, UIOpenOptions? options = null): every argument is passed as null.
                    method.MakeGenericMethod(viewType).Invoke(ui, new object[method.GetParameters().Length]);
                    return true;
                }
                error = "UIService has no generic method named " + methodName + ".";
            }
            catch (Exception ex)
            {
                error = (ex.InnerException ?? ex).Message;
            }
            return false;
        }

        private void DrawLive()
        {
            UIService ui = _liveUi;
            if (ui == null)
            {
                GameCoreEditorUI.EmptyStateFill(_liveMessage ?? "Enter Play Mode to control views from here.");
                return;
            }

            UIRoot root = ui.ActiveRoot;
            int queued = ui.PendingPopupCount;

            GameCoreEditorUI.BeginToolbar();
            GUILayout.Label("UI root", EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            using (new EditorGUI.DisabledScope(root == null))
            {
                if (GameCoreEditorUI.ToolbarButton(root != null ? root.name : "(none)", 0f, "Select the active UIRoot in the Hierarchy") && root != null)
                {
                    Selection.activeGameObject = root.gameObject;
                    EditorGUIUtility.PingObject(root.gameObject);
                }
            }
            GUILayout.Space(8f);
            GUILayout.Label("Queued popups: " + queued, EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            using (new EditorGUI.DisabledScope(queued == 0))
            {
                if (GameCoreEditorUI.ToolbarButton("Clear queue", 0f, "Drops the popups waiting in the priority queue"))
                    RunLive("Popup queue cleared (" + queued + ").", () => ui.ClearPopupQueue());
            }
            GUILayout.FlexibleSpace();
            bool blocked = root != null && root.InputBlocker != null && root.InputBlocker.activeSelf;
            bool wantBlocked = GameCoreEditorUI.ToolbarToggle(blocked, "Input blocked", 0f,
                "Calls SetInputBlocked. The service counts blocks, so the game may keep input blocked after you release yours.");
            if (wantBlocked != blocked)
                RunLive("SetInputBlocked(" + (wantBlocked ? "true" : "false") + ").", () => ui.SetInputBlocked(wantBlocked));
            GameCoreEditorUI.EndToolbar();

            GameCoreEditorUI.BeginToolbar();
            if (GameCoreEditorUI.ToolbarButton("Close top popup", 0f, "CloseTopAsync(UILayer.Popup)"))
                RunLive("Close top popup requested.", () => ui.CloseTopAsync(UILayer.Popup).Forget());
            if (GameCoreEditorUI.ToolbarButton("Close all", 0f, "CloseAllAsync(): closes every layer and clears the popup queue"))
                RunLive("Close all requested.", () => ui.CloseAllAsync().Forget());
            if (GameCoreEditorUI.ToolbarButton("Go back", 0f, "GoBackAsync(): top popup first, then the previous screen"))
                RunLive("Go back requested.", () => ui.GoBackAsync().Forget());
            GUILayout.FlexibleSpace();
            GUILayout.Label(_liveRows.Count + " view types", EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            GameCoreEditorUI.EndToolbar();

            GameCoreEditorUI.BeginSplit(_liveSplit, GameCoreEditorUI.PaneWidth);
            float width = _liveSplit.LeftWidth;
            bool showLayer = width >= 380f;

            Rect header = GameCoreEditorUI.HeaderRow();
            GameCoreEditorUI.TakeRight(ref header, GUI.skin.verticalScrollbar.fixedWidth + 100f);
            if (showLayer) GUI.Label(GameCoreEditorUI.TakeRight(ref header, 80f), "Layer", GameCoreEditorUI.HeaderLabel);
            GUI.Label(GameCoreEditorUI.TakeRight(ref header, 96f), "State", GameCoreEditorUI.HeaderLabel);
            GUI.Label(header, "View", GameCoreEditorUI.HeaderLabel);

            _liveScroll = EditorGUILayout.BeginScrollView(_liveScroll, GUILayout.ExpandHeight(true));
            if (_liveRows.Count == 0)
                GUILayout.Label("No views yet.\n\nSelect the catalog the game uses in the toolbar to list its views here.", GameCoreEditorUI.EmptyState);
            for (int i = 0; i < _liveRows.Count; i++)
                DrawLiveRow(i, _liveRows[i], ui, showLayer);
            EditorGUILayout.EndScrollView();

            GameCoreEditorUI.SplitDivider(_liveSplit);

            Rect historyHeader = GameCoreEditorUI.HeaderRow();
            if (GUI.Button(GameCoreEditorUI.TakeRight(ref historyHeader, 46f), "Clear", EditorStyles.miniButton)) _deferred += _history.Clear;
            GUI.Label(historyHeader, "History (last " + HistoryLimit + ", time since play start)", GameCoreEditorUI.HeaderLabel);
            _historyScroll = EditorGUILayout.BeginScrollView(_historyScroll, GUILayout.ExpandHeight(true));
            if (_history.Count == 0)
                GUILayout.Label("Open or close a view to see it here.", GameCoreEditorUI.EmptyState);
            for (int i = 0; i < _history.Count; i++)
                GUILayout.Label(_history[i], GameCoreEditorUI.RowLabelMuted, GUILayout.Height(18f));
            EditorGUILayout.EndScrollView();
            GameCoreEditorUI.EndSplit();
        }

        private void DrawLiveRow(int index, LiveRow row, UIService ui, bool showLayer)
        {
            Rect rect = PlainRow(index, false);
            Rect pingRect = GameCoreEditorUI.TakeRight(ref rect, 46f);
            Rect actionRect = GameCoreEditorUI.TakeRight(ref rect, 54f);
            if (showLayer) GUI.Label(GameCoreEditorUI.TakeRight(ref rect, 80f), row.Layer, GameCoreEditorUI.RowLabelMuted);
            Rect stateRect = GameCoreEditorUI.TakeRight(ref rect, 96f);
            GUI.Label(rect, row.Type.Name, GameCoreEditorUI.RowLabel);

            if (row.State == 2) GameCoreEditorUI.Pill(stateRect, "OPEN", GameCoreEditorUI.Good);
            else if (row.State == 1) GameCoreEditorUI.Pill(stateRect, "HIDDEN", GameCoreEditorUI.Neutral);
            else GameCoreEditorUI.Pill(stateRect, "NOT CREATED", new Color(0.36f, 0.39f, 0.44f, 0.55f));

            bool open = row.State == 2;
            if (GUI.Button(GameCoreEditorUI.Inset(actionRect, 2f, 2f), open ? "Close" : "Open", EditorStyles.miniButton))
            {
                string name = row.Type.Name;
                if (InvokeViewMethod(ui, open ? "Close" : "Open", row.Type, out string error))
                {
                    SetStatus(open
                        ? "Close<" + name + ">() requested."
                        : "Open<" + name + ">() requested without a model. If it does not appear, check the Console: a view that needs a model must be opened from game code.");
                }
                else
                {
                    SetStatus("Could not " + (open ? "close " : "open ") + name + ": " + error + " Open it from game code if it needs a model.", MessageType.Error);
                }
            }

            using (new EditorGUI.DisabledScope(row.State == 0))
            {
                if (GUI.Button(GameCoreEditorUI.Inset(pingRect, 2f, 2f), new GUIContent("Ping", "Select the live instance in the Hierarchy"), EditorStyles.miniButton))
                {
                    Object instance = FindLiveInstance(row.Type);
                    if (instance != null)
                    {
                        Selection.activeObject = instance is Component component ? component.gameObject : instance;
                        EditorGUIUtility.PingObject(Selection.activeObject);
                    }
                    else
                    {
                        SetStatus("No live instance of " + row.Type.Name + " found in the loaded scenes.", MessageType.Warning);
                    }
                }
            }
        }

        private void RunLive(string doneMessage, Action action)
        {
            try
            {
                action();
                SetStatus(doneMessage);
            }
            catch (Exception ex)
            {
                SetStatus(ex.Message, MessageType.Error);
            }
        }

        // ---------------------------------------------------------------- create view

        private void LoadCreatePrefs()
        {
            _create = new ViewScaffoldOptions();
            string json = EditorPrefs.GetString(Prefs + "CreateOptions", "");
            if (!string.IsNullOrEmpty(json))
            {
                try { JsonUtility.FromJsonOverwrite(json, _create); }
                catch (Exception) { _create = new ViewScaffoldOptions(); }
            }
            if (string.IsNullOrEmpty(_create.Namespace)) _create.Namespace = UIViewScaffolder.DefaultNamespace;
            if (string.IsNullOrEmpty(_create.ScriptsFolder)) _create.ScriptsFolder = UIViewScaffolder.DefaultScriptsFolder;
            if (string.IsNullOrEmpty(_create.PrefabsFolder)) _create.PrefabsFolder = UIViewScaffolder.DefaultPrefabsFolder;
            _createRawName = string.IsNullOrEmpty(_create.Name) ? "Shop" : _create.Name;
        }

        private void SaveCreatePrefs()
        {
            _create.Name = _createRawName ?? "";
            EditorPrefs.SetString(Prefs + "CreateOptions", JsonUtility.ToJson(_create));
        }

        /// <summary>The options a "Create view" run would use right now: sanitized name and namespace, the selected catalog.</summary>
        public ViewScaffoldOptions BuildCreateOptions()
        {
            string catalogPath = _catalog != null ? AssetDatabase.GetAssetPath(_catalog) : "";
            return new ViewScaffoldOptions
            {
                Name = SanitizeName(_createRawName),
                Namespace = UIViewScaffolder.SanitizeNamespace(_create.Namespace),
                Layer = _create.Layer,
                CreatePresenter = _create.CreatePresenter,
                CreateModel = _create.CreateModel,
                UseBackdrop = _create.UseBackdrop,
                CloseOnBackdropClick = _create.UseBackdrop && _create.CloseOnBackdropClick,
                AddCloseButton = _create.AddCloseButton,
                ScriptsFolder = _create.ScriptsFolder,
                PrefabsFolder = _create.PrefabsFolder,
                AddToCatalog = _create.AddToCatalog && !string.IsNullOrEmpty(catalogPath),
                CatalogGuid = string.IsNullOrEmpty(catalogPath) ? "" : AssetDatabase.AssetPathToGUID(catalogPath)
            };
        }

        private void RefreshCreatePreview()
        {
            _createResolved = BuildCreateOptions();
            _createError = UIViewScaffolder.Validate(_createResolved);
            if (_createError != null)
            {
                _createFiles = s_NoStrings;
                _createConflicts = s_NoStrings;
                return;
            }
            _createFiles = UIViewScaffolder.ListOutputFiles(_createResolved);
            _createConflicts = UIViewScaffolder.FindConflicts(_createResolved);
        }

        private void DrawCreate()
        {
            ViewScaffoldOptions resolved = _createResolved;
            _createScroll = EditorGUILayout.BeginScrollView(_createScroll, GUILayout.ExpandHeight(true));
            GUILayout.Space(6f);
            GUILayout.Label("Create a view: scripts, prefab and catalog entry in one run", GameCoreEditorUI.Title);
            GUILayout.Label("Unity recompiles after the scripts are written; the prefab is built automatically right after that.", GameCoreEditorUI.WrapMini);
            GUILayout.Space(6f);

            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 150f;
            EditorGUI.BeginChangeCheck();

            _createRawName = EditorGUILayout.TextField(new GUIContent("Name", "Without the View suffix, for example Shop"), _createRawName);
            string classes = _createError != null && string.IsNullOrEmpty(resolved.Name)
                ? ""
                : resolved.ViewClassName + (resolved.CreatePresenter ? ", " + resolved.PresenterClassName : "") + (resolved.CreateModel ? ", " + resolved.ModelClassName : "");
            EditorGUILayout.LabelField(" ", classes, GameCoreEditorUI.RowLabelMuted);
            _create.Namespace = EditorGUILayout.TextField("Namespace", _create.Namespace);
            _create.Layer = (UILayer)EditorGUILayout.EnumPopup("Layer", _create.Layer);
            _create.CreatePresenter = EditorGUILayout.Toggle(new GUIContent("Create Presenter", "Generates <Name>Presenter : UIPresenterBase<<Name>View, model>"), _create.CreatePresenter);
            _create.CreateModel = EditorGUILayout.Toggle(new GUIContent("Create Model class", "Generates <Name>Model and uses it as the presenter's (or the view's) model type"), _create.CreateModel);
            _create.UseBackdrop = EditorGUILayout.Toggle(new GUIContent("Backdrop", "Dim the screen behind the view (popup layer)"), _create.UseBackdrop);
            using (new EditorGUI.DisabledScope(!_create.UseBackdrop))
            {
                EditorGUI.indentLevel++;
                _create.CloseOnBackdropClick = EditorGUILayout.Toggle("Close on backdrop click", _create.CloseOnBackdropClick);
                EditorGUI.indentLevel--;
            }
            _create.AddCloseButton = EditorGUILayout.Toggle(new GUIContent("Add close button", "Adds a CloseButton to the prefab, wired into the view's _closeButton field"), _create.AddCloseButton);
            _create.ScriptsFolder = FolderField("Scripts folder", _create.ScriptsFolder, true);
            _create.PrefabsFolder = FolderField("Prefabs folder", _create.PrefabsFolder, false);
            using (new EditorGUI.DisabledScope(_catalog == null))
            {
                _create.AddToCatalog = EditorGUILayout.Toggle(
                    new GUIContent("Add to catalog", _catalog != null ? "Adds the new prefab to '" + _catalog.name + "'" : "Select a catalog in the toolbar first"), _create.AddToCatalog);
            }
            EditorGUILayout.LabelField(" ", _catalog != null ? "Catalog: " + _catalog.name : "No catalog selected in the toolbar", GameCoreEditorUI.RowLabelMuted);

            if (EditorGUI.EndChangeCheck()) SaveCreatePrefs();
            EditorGUIUtility.labelWidth = labelWidth;

            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(new GUIContent("Reset", "Restore the default name, namespace, folders and toggles"), GUILayout.Width(70f)))
            {
                _deferred += () =>
                {
                    EditorPrefs.DeleteKey(Prefs + "CreateOptions");
                    LoadCreatePrefs();
                    GUI.FocusControl(null);
                    SetStatus("Create View options reset to their defaults.");
                };
            }
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(6f);
            GUILayout.Label("Files that will be created", EditorStyles.boldLabel);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            if (_createFiles.Count == 0)
                GUILayout.Label("Fix the inputs above to see the file list.", GameCoreEditorUI.WrapMini);
            for (int i = 0; i < _createFiles.Count; i++)
            {
                bool conflict = _createConflicts.Contains(_createFiles[i]);
                Color previous = GUI.contentColor;
                if (conflict) GUI.contentColor = new Color(1f, 0.45f, 0.42f);
                GUILayout.Label(_createFiles[i] + (conflict ? "    already exists" : ""), GameCoreEditorUI.RowLabel, GUILayout.Height(18f));
                GUI.contentColor = previous;
            }
            EditorGUILayout.EndVertical();

            string blocked = _createError;
            if (blocked == null && _createConflicts.Count > 0) blocked = "Nothing is overwritten. Rename the view or move the existing files listed above.";
            if (blocked == null && UIViewScaffolder.PendingJob != null) blocked = "Another view is still waiting for its prefab (see the banner above).";
            if (blocked == null && EditorApplication.isCompiling) blocked = "Unity is compiling scripts.";
            if (blocked == null && EditorApplication.isPlayingOrWillChangePlaymode) blocked = "Leave Play Mode to create a view.";

            GUILayout.Space(4f);
            GUILayout.Label(blocked ?? "", GameCoreEditorUI.WrapMini);
            using (new EditorGUI.DisabledScope(blocked != null))
            {
                if (GUILayout.Button(new GUIContent("Create view", blocked ?? "Write the scripts, then build the prefab after the recompile"), GUILayout.Height(28f)))
                    _deferred += StartCreate;
            }
            GUILayout.Space(8f);
            EditorGUILayout.EndScrollView();
        }

        private string FolderField(string label, string value, bool scripts)
        {
            EditorGUILayout.BeginHorizontal();
            value = EditorGUILayout.TextField(new GUIContent(label, "Inside Assets. <Name> is replaced by the view name."), value);
            if (GUILayout.Button(new GUIContent("…", "Pick a folder inside Assets"), GUILayout.Width(28f)))
                _deferred += () => PickFolder(scripts);
            EditorGUILayout.EndHorizontal();
            return value;
        }

        private void PickFolder(bool scripts)
        {
            string name = SanitizeName(_createRawName);
            string current = UIViewScaffolder.ResolveFolder(scripts ? _create.ScriptsFolder : _create.PrefabsFolder, name);
            string dataPath = Application.dataPath.Replace('\\', '/');
            string start = current.StartsWith("Assets", StringComparison.Ordinal) && Directory.Exists(current) ? Path.GetFullPath(current) : dataPath;

            string picked = EditorUtility.OpenFolderPanel(scripts ? "Folder for the new scripts" : "Folder for the new prefab", start, "");
            if (string.IsNullOrEmpty(picked)) return;
            picked = picked.Replace('\\', '/').TrimEnd('/');
            if (!string.Equals(picked, dataPath, StringComparison.OrdinalIgnoreCase) && !picked.StartsWith(dataPath + "/", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Pick a folder inside this project's Assets folder.", MessageType.Warning);
                return;
            }

            string relative = "Assets" + picked.Substring(dataPath.Length);
            if (scripts) _create.ScriptsFolder = relative;
            else _create.PrefabsFolder = relative;
            SaveCreatePrefs();
            GUI.FocusControl(null);
        }

        private void StartCreate()
        {
            SaveCreatePrefs();
            bool started = UIViewScaffolder.Begin(BuildCreateOptions(), out string message);
            SetStatus(message, started ? MessageType.None : MessageType.Warning);
        }

        // ---------------------------------------------------------------- generator API kept for callers and tests

        /// <summary>Strips a trailing "View" and anything that is not a letter, digit or underscore.</summary>
        public static string SanitizeName(string raw) => UIViewScaffolder.SanitizeName(raw);

        /// <summary>Returns a message when the name is empty or does not start with a letter or underscore, otherwise null.</summary>
        public static string ValidateName(string baseName) => UIViewScaffolder.ValidateName(baseName);

        /// <summary>Source of &lt;baseName&gt;View with a close button and a presenter-driven close.</summary>
        public static string BuildViewSource(string baseName, string ns) => UIViewScaffolder.BuildViewSource(BasicOptions(baseName, ns));

        /// <summary>Source of &lt;baseName&gt;Presenter : UIPresenterBase&lt;&lt;baseName&gt;View, object&gt;.</summary>
        public static string BuildPresenterSource(string baseName, string ns) => UIViewScaffolder.BuildPresenterSource(BasicOptions(baseName, ns));

        private static ViewScaffoldOptions BasicOptions(string baseName, string ns)
        {
            return new ViewScaffoldOptions
            {
                Name = baseName,
                Namespace = string.IsNullOrWhiteSpace(ns) ? UIViewScaffolder.DefaultNamespace : ns.Trim(),
                CreatePresenter = true,
                CreateModel = false,
                AddCloseButton = true
            };
        }

        // ---------------------------------------------------------------- menu

        [MenuItem("GameCore/UI/UI Manager (Hub)", false, 23)]
        private static void OpenInHub() => GameCoreDashboardWindow.Open("core.ui");

        [MenuItem("GameCore/UI/UI Manager (Window)", false, 24)]
        private static void OpenInWindow() => GameCoreToolWindow.Open<UIDashboardTab>("GameCore UI", new Vector2(760f, 480f));

        [MenuItem("GameCore/UI/Create View…", false, 25)]
        private static void OpenCreateView()
        {
            GameCoreToolWindow window = GameCoreToolWindow.Open<UIDashboardTab>("GameCore UI", new Vector2(760f, 480f));
            if (window != null && window.Tab is UIDashboardTab tab) tab.SetMode(Mode.Create);
        }

        [MenuItem("Assets/GameCore/Add To UI Catalog", true)]
        private static bool AddSelectionToCatalogValidate()
        {
            foreach (GameObject prefab in Selection.GetFiltered<GameObject>(SelectionMode.Assets))
                if (prefab != null && prefab.GetComponent<UIViewBase>() != null) return true;
            return false;
        }

        [MenuItem("Assets/GameCore/Add To UI Catalog", false, 2000)]
        private static void AddSelectionToCatalog()
        {
            UICatalogSO catalog = LoadRememberedCatalog();
            if (catalog == null)
            {
                EditorUtility.DisplayDialog("Add To UI Catalog",
                    "This project has no UICatalogSO yet. Open GameCore > UI > UI Manager and click \"New…\" to create one.", "OK");
                return;
            }

            var skipped = new List<string>();
            int added = UIViewScaffolder.AddPrefabsToCatalog(catalog, Selection.GetFiltered<GameObject>(SelectionMode.Assets), skipped);
            if (added > 0) AssetDatabase.SaveAssetIfDirty(catalog);
            Debug.Log("[GameCore] Added " + added + " view prefab(s) to '" + catalog.name + "'." +
                      (skipped.Count > 0 ? " Skipped: " + string.Join(", ", skipped) + "." : ""), catalog);
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }
    }
}
#endif
