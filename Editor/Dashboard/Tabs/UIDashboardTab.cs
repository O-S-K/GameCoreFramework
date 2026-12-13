#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// UI tooling: live list of views with Open / Close while playing, a UICatalogSO checker with
    /// "add selected prefabs", and a generator that writes a View + Presenter script pair.
    /// </summary>
    public sealed class UIDashboardTab : IGameCoreDashboardTab
    {
        private readonly List<string> _problems = new List<string>();
        private UICatalogSO _catalog;
        private Vector2 _catalogScroll;

        private string _newViewName = "Shop";
        private string _newNamespace = "Game.UI";
        private string _newFolder = "Assets/Scripts/UI";
        private bool _newWithPresenter = true;
        private string _generatorStatus;

        public string Id => "core.ui";
        public string Title => "UI Views";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 32;
        public string BadgeText => _problems.Count > 0 ? "WARN " + _problems.Count : "";

        public void OnEnable()
        {
            if (_catalog == null)
            {
                string[] guids = AssetDatabase.FindAssets("t:UICatalogSO");
                if (guids.Length > 0)
                    _catalog = AssetDatabase.LoadAssetAtPath<UICatalogSO>(AssetDatabase.GUIDToAssetPath(guids[0]));
            }
            Validate();
        }

        public void OnDisable() { }
        public void OnInspectorUpdate() { }

        public void OnGUI()
        {
            DrawLiveCard();
            DrawCatalogCard();
            DrawGeneratorCard();
        }

        // ---------------------------------------------------------------- live

        private void DrawLiveCard()
        {
            GameCoreDashboardStyles.BeginCard("Live views", "Views the running IUIService has created so far.");

            if (!Application.isPlaying || GameCoreContext.RootContainer == null ||
                !GameCoreContext.RootContainer.TryResolve<IUIService>(out var service) ||
                !(service is UIService ui))
            {
                EditorGUILayout.LabelField("Enter Play Mode with the UI module installed to open and close views from here.", GameCoreDashboardStyles.MutedLabel);
                GameCoreDashboardStyles.EndCard();
                return;
            }

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Popups waiting in queue: " + ui.PendingPopupCount, EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Close top popup", EditorStyles.miniButton, GUILayout.Width(110f)))
                ui.CloseTop(UILayer.Popup);
            if (GUILayout.Button("Clear popup queue", EditorStyles.miniButton, GUILayout.Width(120f)))
                ui.ClearPopupQueue();
            EditorGUILayout.EndHorizontal();

            IReadOnlyDictionary<Type, bool> snapshot = ui.GetOpenViewsSnapshot();
            if (snapshot.Count == 0)
                EditorGUILayout.LabelField("No view has been opened yet.", GameCoreDashboardStyles.MutedLabel);

            foreach (KeyValuePair<Type, bool> kv in snapshot)
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(kv.Key.Name, GUILayout.MinWidth(180f));
                GameCoreDashboardStyles.DrawStatusPill(kv.Value ? "OPEN" : "HIDDEN",
                    kv.Value ? new Color(0.18f, 0.56f, 0.34f) : new Color(0.32f, 0.35f, 0.40f));
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(kv.Value ? "Close" : "Open", EditorStyles.miniButton, GUILayout.Width(60f)))
                    InvokeGeneric(ui, kv.Value ? "Close" : "Open", kv.Key);
                EditorGUILayout.EndHorizontal();
            }

            GameCoreDashboardStyles.EndCard();
        }

        // Open<TView>(object model, UIOpenOptions? options) and Close<TView>() are generic; the tab only has the Type.
        private static void InvokeGeneric(UIService ui, string methodName, Type viewType)
        {
            try
            {
                foreach (MethodInfo method in typeof(UIService).GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (method.Name != methodName || !method.IsGenericMethodDefinition) continue;
                    ParameterInfo[] parameters = method.GetParameters();
                    method.MakeGenericMethod(viewType).Invoke(ui, new object[parameters.Length]);
                    return;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[GameCore] Could not " + methodName.ToLowerInvariant() + " " + viewType.Name + ": " + (ex.InnerException ?? ex).Message);
            }
        }

        // ---------------------------------------------------------------- catalog

        private void DrawCatalogCard()
        {
            GameCoreDashboardStyles.BeginCard("UI catalog", "Maps each View type to its prefab (or Addressables key) so Core.UI.Open<TView>() can find it.");

            EditorGUILayout.BeginHorizontal();
            var picked = (UICatalogSO)EditorGUILayout.ObjectField(_catalog, typeof(UICatalogSO), false);
            if (picked != _catalog)
            {
                _catalog = picked;
                Validate();
            }
            if (GUILayout.Button("New…", GUILayout.Width(50f)))
                CreateCatalog();
            EditorGUILayout.EndHorizontal();

            if (_catalog == null)
            {
                EditorGUILayout.HelpBox("Pick or create a UICatalogSO, then assign it to GameCoreRoot > UI Catalog.", MessageType.Info);
                GameCoreDashboardStyles.EndCard();
                return;
            }

            for (int i = 0; i < _problems.Count; i++)
                EditorGUILayout.HelpBox(_problems[i], MessageType.Warning);

            _catalogScroll = EditorGUILayout.BeginScrollView(_catalogScroll, GUILayout.MaxHeight(240f));
            for (int i = 0; i < _catalog.Entries.Count; i++)
            {
                UIViewCatalogEntry entry = _catalog.Entries[i];
                if (entry == null) continue;

                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(string.IsNullOrEmpty(entry.ViewTypeName) ? "(unknown view)" : entry.ViewTypeName, GUILayout.MinWidth(170f));
                UIViewBase view = entry.Prefab != null ? entry.Prefab.GetComponent<UIViewBase>() : null;
                EditorGUILayout.LabelField(view != null ? view.Layer.ToString() : "", GameCoreDashboardStyles.MutedLabel, GUILayout.Width(80f));
                EditorGUILayout.LabelField(
                    entry.Prefab != null ? "Prefab" : (!string.IsNullOrEmpty(entry.AssetKey) ? "Key: " + entry.AssetKey : "—"),
                    GameCoreDashboardStyles.MutedLabel, GUILayout.MinWidth(110f));

                EditorGUI.BeginChangeCheck();
                bool preload = GUILayout.Toggle(entry.PreloadOnInit, "Preload", EditorStyles.miniButton, GUILayout.Width(64f));
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_catalog, "Change UI preload");
                    entry.PreloadOnInit = preload;
                    EditorUtility.SetDirty(_catalog);
                }

                using (new EditorGUI.DisabledScope(entry.Prefab == null))
                {
                    if (GUILayout.Button("Ping", EditorStyles.miniButton, GUILayout.Width(40f)))
                        EditorGUIUtility.PingObject(entry.Prefab);
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Add selected view prefabs"))
                AddSelectedPrefabs();
            if (GUILayout.Button("Edit all fields in the Inspector"))
                Selection.activeObject = _catalog;
            EditorGUILayout.EndHorizontal();

            GameCoreDashboardStyles.EndCard();
        }

        /// <summary>Problems that make Open&lt;TView&gt;() fail: no prefab and no key, a prefab without a view component, a view listed twice.</summary>
        public static List<string> FindProblems(UICatalogSO catalog)
        {
            var problems = new List<string>();
            if (catalog == null || catalog.Entries == null) return problems;

            var seen = new HashSet<string>();
            for (int i = 0; i < catalog.Entries.Count; i++)
            {
                UIViewCatalogEntry entry = catalog.Entries[i];
                if (entry == null) continue;
                string label = string.IsNullOrEmpty(entry.ViewTypeName) ? "Entry #" + (i + 1) : "'" + entry.ViewTypeName + "'";

                if (entry.Prefab == null && string.IsNullOrEmpty(entry.AssetKey))
                    problems.Add(label + " has neither a prefab nor an asset key.");
                else if (entry.Prefab != null && entry.Prefab.GetComponent<UIViewBase>() == null)
                    problems.Add(label + ": prefab '" + entry.Prefab.name + "' has no UIViewBase component on its root.");

                if (!string.IsNullOrEmpty(entry.ViewTypeName) && !seen.Add(entry.ViewTypeName))
                    problems.Add("View " + label + " is listed more than once; only the last entry is used.");
            }
            return problems;
        }

        private void Validate()
        {
            _problems.Clear();
            _problems.AddRange(FindProblems(_catalog));
        }

        private void CreateCatalog()
        {
            string path = EditorUtility.SaveFilePanelInProject("Create UI Catalog", "UICatalogSO", "asset", "Where should the UI catalog be saved?");
            if (string.IsNullOrEmpty(path)) return;
            var asset = ScriptableObject.CreateInstance<UICatalogSO>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            _catalog = asset;
            Validate();
            EditorGUIUtility.PingObject(asset);
        }

        private void AddSelectedPrefabs()
        {
            var existing = new HashSet<GameObject>();
            for (int i = 0; i < _catalog.Entries.Count; i++)
                if (_catalog.Entries[i] != null && _catalog.Entries[i].Prefab != null)
                    existing.Add(_catalog.Entries[i].Prefab);

            int added = 0;
            Undo.RecordObject(_catalog, "Add UI views");
            foreach (UnityEngine.Object obj in Selection.GetFiltered(typeof(GameObject), SelectionMode.Assets))
            {
                var prefab = (GameObject)obj;
                if (!PrefabUtility.IsPartOfPrefabAsset(prefab) || existing.Contains(prefab)) continue;
                var view = prefab.GetComponent<UIViewBase>();
                if (view == null) continue;
                string typeName = view.GetType().Name;
                _catalog.Entries.Add(new UIViewCatalogEntry { ViewTypeName = typeName, AssetKey = typeName, Prefab = prefab });
                existing.Add(prefab);
                added++;
            }

            if (added > 0)
            {
                EditorUtility.SetDirty(_catalog);
                AssetDatabase.SaveAssets();
                Validate();
            }
            else
            {
                EditorUtility.DisplayDialog("Add selected view prefabs",
                    "Select prefabs whose root has a UIViewBase component. Prefabs already in the catalog are skipped.", "OK");
            }
        }

        // ---------------------------------------------------------------- generator

        private void DrawGeneratorCard()
        {
            GameCoreDashboardStyles.BeginCard("Create a View",
                "Writes <Name>View.cs (MonoBehaviour for the prefab) and, optionally, <Name>Presenter.cs (logic, auto-wired by the DI container).");

            _newViewName = EditorGUILayout.TextField("Name", _newViewName);
            _newNamespace = EditorGUILayout.TextField("Namespace", _newNamespace);
            EditorGUILayout.BeginHorizontal();
            _newFolder = EditorGUILayout.TextField("Folder", _newFolder);
            if (GUILayout.Button("…", GUILayout.Width(28f)))
            {
                string picked = EditorUtility.OpenFolderPanel("Folder for the new scripts", Application.dataPath, "");
                if (!string.IsNullOrEmpty(picked) && picked.Replace('\\', '/').StartsWith(Application.dataPath, StringComparison.OrdinalIgnoreCase))
                    _newFolder = "Assets" + picked.Replace('\\', '/').Substring(Application.dataPath.Length);
            }
            EditorGUILayout.EndHorizontal();
            _newWithPresenter = EditorGUILayout.ToggleLeft("Also create a Presenter", _newWithPresenter);

            string baseName = SanitizeName(_newViewName);
            string nameError = ValidateName(baseName);
            if (nameError != null)
                EditorGUILayout.HelpBox(nameError, MessageType.Warning);

            using (new EditorGUI.DisabledScope(nameError != null))
            {
                if (GUILayout.Button("Create " + baseName + "View" + (_newWithPresenter ? " + " + baseName + "Presenter" : "")))
                    Generate(baseName);
            }

            if (!string.IsNullOrEmpty(_generatorStatus))
                EditorGUILayout.HelpBox(_generatorStatus, MessageType.Info);

            GameCoreDashboardStyles.EndCard();
        }

        /// <summary>Strips a trailing "View" and anything that is not a letter, digit or underscore.</summary>
        public static string SanitizeName(string raw)
        {
            string name = Regex.Replace(raw ?? "", @"[^A-Za-z0-9_]", "");
            if (name.EndsWith("View", StringComparison.Ordinal) && name.Length > 4)
                name = name.Substring(0, name.Length - 4);
            return name;
        }

        public static string ValidateName(string baseName)
        {
            if (string.IsNullOrEmpty(baseName)) return "Enter a name, for example \"Shop\" (creates ShopView).";
            if (!char.IsLetter(baseName[0]) && baseName[0] != '_') return "The name must start with a letter.";
            return null;
        }

        public static string BuildViewSource(string baseName, string ns)
        {
            var sb = new StringBuilder(1024);
            sb.AppendLine("using System;");
            sb.AppendLine("using GameCore.UI;");
            sb.AppendLine("using UnityEngine;");
            sb.AppendLine("using UnityEngine.UI;");
            sb.AppendLine();
            sb.AppendLine("namespace " + ns);
            sb.AppendLine("{");
            sb.AppendLine("    /// <summary>");
            sb.AppendLine("    /// Put this on the root of the " + baseName + " prefab, set its Layer in the Inspector,");
            sb.AppendLine("    /// then add the prefab to the UICatalogSO. Open it with Core.UI.Open<" + baseName + "View>().");
            sb.AppendLine("    /// </summary>");
            sb.AppendLine("    public sealed class " + baseName + "View : UIViewBase");
            sb.AppendLine("    {");
            sb.AppendLine("        [SerializeField] private Button _closeButton;");
            sb.AppendLine();
            sb.AppendLine("        public event Action CloseClicked;");
            sb.AppendLine();
            sb.AppendLine("        private void Awake()");
            sb.AppendLine("        {");
            sb.AppendLine("            if (_closeButton != null)");
            sb.AppendLine("                _closeButton.onClick.AddListener(() => CloseClicked?.Invoke());");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        protected override void OnShown() { }");
            sb.AppendLine();
            sb.AppendLine("        protected override void OnHidden() { }");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        public static string BuildPresenterSource(string baseName, string ns)
        {
            var sb = new StringBuilder(1024);
            sb.AppendLine("using System.Threading;");
            sb.AppendLine("using Cysharp.Threading.Tasks;");
            sb.AppendLine("using GameCore.Abstractions;");
            sb.AppendLine("using GameCore.UI;");
            sb.AppendLine();
            sb.AppendLine("namespace " + ns);
            sb.AppendLine("{");
            sb.AppendLine("    /// <summary>");
            sb.AppendLine("    /// Logic for " + baseName + "View. Register it once at boot:");
            sb.AppendLine("    /// Core.UI.BindPresenter<" + baseName + "View, " + baseName + "Presenter>();");
            sb.AppendLine("    /// Constructor parameters are resolved from the DI container.");
            sb.AppendLine("    /// </summary>");
            sb.AppendLine("    public sealed class " + baseName + "Presenter : UIPresenterBase<" + baseName + "View, object>");
            sb.AppendLine("    {");
            sb.AppendLine("        private readonly IUIService _ui;");
            sb.AppendLine();
            sb.AppendLine("        public " + baseName + "Presenter(IUIService ui) => _ui = ui;");
            sb.AppendLine();
            sb.AppendLine("        protected override UniTask OnOpenAsync(object model, CancellationToken ct)");
            sb.AppendLine("        {");
            sb.AppendLine("            View.CloseClicked += HandleClose;");
            sb.AppendLine("            return UniTask.CompletedTask;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        protected override void OnClose()");
            sb.AppendLine("        {");
            sb.AppendLine("            if (View != null) View.CloseClicked -= HandleClose;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private void HandleClose() => _ui.Close<" + baseName + "View>();");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private void Generate(string baseName)
        {
            string folder = (_newFolder ?? "").Replace('\\', '/').TrimEnd('/');
            if (!folder.StartsWith("Assets", StringComparison.Ordinal))
            {
                _generatorStatus = "The folder must be inside Assets.";
                return;
            }

            string ns = string.IsNullOrWhiteSpace(_newNamespace) ? "Game.UI" : _newNamespace.Trim();
            string viewPath = folder + "/" + baseName + "View.cs";
            string presenterPath = folder + "/" + baseName + "Presenter.cs";

            if (File.Exists(viewPath) || (_newWithPresenter && File.Exists(presenterPath)))
            {
                _generatorStatus = "Nothing written: " + baseName + "View.cs or " + baseName + "Presenter.cs already exists in " + folder + ".";
                return;
            }

            Directory.CreateDirectory(folder);
            File.WriteAllText(viewPath, BuildViewSource(baseName, ns));
            if (_newWithPresenter)
                File.WriteAllText(presenterPath, BuildPresenterSource(baseName, ns));
            AssetDatabase.Refresh();

            _generatorStatus = "Created " + viewPath + (_newWithPresenter ? " and " + presenterPath : "") +
                               ". Next: add " + baseName + "View to a UI prefab's root, then use \"Add selected view prefabs\" above.";
            EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<MonoScript>(viewPath));
        }

        [MenuItem("GameCore/UI/UI Views && Create View", false, 23)]
        private static void OpenTab() => GameCoreDashboardWindow.Open("core.ui");
    }
}
#endif
