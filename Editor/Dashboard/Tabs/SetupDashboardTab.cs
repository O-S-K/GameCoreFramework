#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using GameCore.Audio;
using GameCore.Kernel;
using GameCore.Pooling;
using GameCore.UI;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// Project setup: a checklist of what the open scene still needs (with one-click fixes), config asset creation,
    /// code generators for the files every project starts with, companion package install, and shortcuts to the module tools.
    /// </summary>
    public sealed class SetupDashboardTab : IGameCoreDashboardTab, IGameCoreFillTab
    {
        private const string PrefsNamespace = "GameCore.Setup.Namespace";
        private const string PrefsScriptsFolder = "GameCore.Setup.ScriptsFolder";
        private const string PrefsConfigFolder = "GameCore.Setup.ConfigFolder";

        private struct Check
        {
            public string Label;
            public string Detail;
            public bool Ok;
            public bool Optional;
            public string FixLabel;
            public Action Fix;
        }

        private sealed class PackageRow
        {
            public string Name;
            public string Id;
            public string Url;
            public string Purpose;
            public string InstalledVersion;
        }

        private static readonly PackageRow[] KnownPackages =
        {
            new PackageRow { Name = "UniTask", Id = "com.cysharp.unitask", Url = "https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask", Purpose = "Required. Async flows used by every module." },
            new PackageRow { Name = "Addressables", Id = "com.unity.addressables", Url = "com.unity.addressables", Purpose = "Optional. Enables the Addressables asset and scene loaders." },
            new PackageRow { Name = "GameCore Debug", Id = "com.gamecore.debug", Url = "https://github.com/O-S-K/GameCoreDebug.git", Purpose = "Optional. In-game debug console and QA tools." },
            new PackageRow { Name = "GameCore UI Animation", Id = "com.gamecore.uianimation", Url = "https://github.com/O-S-K/GameCoreUIAnimation.git", Purpose = "Optional. UI animation runner and studio." },
            new PackageRow { Name = "GameCore Security", Id = "com.gamecore.security", Url = "https://github.com/O-S-K/GameCoreSecurity.git", Purpose = "Optional. Protected values, key vault, integrity checks." },
        };

        private readonly List<Check> _checks = new List<Check>(10);
        private Vector2 _scroll;
        private double _nextRefresh;
        private string _status = "";
        private MessageType _statusType = MessageType.None;

        private string _namespace = "Game";
        private string _scriptsFolder = "Assets/_Game/Scripts";
        private string _configFolder = "Assets/_Game/Configs";
        private string _bootstrapperName = "GameBootstrapper";
        private string _saveDataName = "PlayerSave";
        private string _serviceName = "ScoreService";
        private bool _serviceTicks = true;

        private bool _foldChecklist = true, _foldConfigs = true, _foldGenerators = true, _foldPackages = true, _foldTools = true;
        private AddRequest _addRequest;
        private string _addingName;

        public string Id => "core.setup";
        public string Title => "Setup & Generators";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 5;

        public string BadgeText
        {
            get
            {
                int missing = 0;
                for (int i = 0; i < _checks.Count; i++)
                    if (!_checks[i].Ok && !_checks[i].Optional) missing++;
                return missing > 0 ? "WARN " + missing : "";
            }
        }

        public void OnEnable()
        {
            _namespace = EditorPrefs.GetString(PrefsNamespace, MakeDefaultNamespace(Application.productName));
            _scriptsFolder = EditorPrefs.GetString(PrefsScriptsFolder, "Assets/_Game/Scripts");
            _configFolder = EditorPrefs.GetString(PrefsConfigFolder, "Assets/_Game/Configs");
            RefreshChecks();
            RefreshPackages();
        }

        public void OnDisable()
        {
            EditorApplication.update -= PollAddRequest;
        }

        public void OnInspectorUpdate()
        {
            if (EditorApplication.timeSinceStartup < _nextRefresh) return;
            _nextRefresh = EditorApplication.timeSinceStartup + 1.5;
            RefreshChecks();
            GameCoreEditorUI.Repaint();
        }

        // ================================================================ GUI

        public void OnGUI()
        {
            GameCoreEditorUI.BeginToolbar();
            GUILayout.Label(EditorSceneManager.GetActiveScene().name, EditorStyles.boldLabel, GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();
            if (GameCoreEditorUI.ToolbarButton("Set up scene (portrait)", 0f, "Creates GameCoreRoot, UIRoot (1080x1920) and an EventSystem if they are missing."))
                RunSceneSetup(portrait: true);
            if (GameCoreEditorUI.ToolbarButton("Set up scene (landscape)", 0f, "Creates GameCoreRoot, UIRoot (1920x1080) and an EventSystem if they are missing."))
                RunSceneSetup(portrait: false);
            if (GameCoreEditorUI.ToolbarButton("Refresh"))
            {
                RefreshChecks();
                RefreshPackages();
            }
            GameCoreEditorUI.EndToolbar();

            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
            GUILayout.BeginVertical(new GUIStyle { padding = new RectOffset(10, 10, 8, 10) });

            if (Section("Scene checklist", ref _foldChecklist)) DrawChecklist();
            if (Section("Config assets", ref _foldConfigs)) DrawConfigs();
            if (Section("Code generators", ref _foldGenerators)) DrawGenerators();
            if (Section("Packages", ref _foldPackages)) DrawPackages();
            if (Section("Module tools", ref _foldTools)) DrawTools();

            GUILayout.EndVertical();
            EditorGUILayout.EndScrollView();

            GameCoreEditorUI.StatusBar(_status, _checks.Count + " checks", _statusType);
        }

        private static bool Section(string title, ref bool open)
        {
            GUILayout.Space(4f);
            Rect rect = GUILayoutUtility.GetRect(10f, 22f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(rect, EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.05f) : new Color(0f, 0f, 0f, 0.06f));
            open = EditorGUI.Foldout(new Rect(rect.x + 4f, rect.y + 2f, rect.width - 8f, 18f), open, title, true, EditorStyles.foldoutHeader);
            GUILayout.Space(2f);
            return open;
        }

        // ---------------------------------------------------------------- checklist

        private void DrawChecklist()
        {
            for (int i = 0; i < _checks.Count; i++)
            {
                Check check = _checks[i];
                Rect row = GameCoreEditorUI.PlainRow(i, 24f);
                Rect pill = GameCoreEditorUI.TakeLeft(ref row, 64f);
                GameCoreEditorUI.Pill(GameCoreEditorUI.Inset(pill, 6f, 0f),
                    check.Ok ? "OK" : (check.Optional ? "OPTIONAL" : "MISSING"),
                    check.Ok ? GameCoreEditorUI.Good : (check.Optional ? GameCoreEditorUI.Neutral : GameCoreEditorUI.Warn));

                if (!check.Ok && check.Fix != null)
                {
                    Rect button = GameCoreEditorUI.TakeRight(ref row, 150f);
                    if (GUI.Button(GameCoreEditorUI.Inset(button, 4f, 2f), check.FixLabel, EditorStyles.miniButton))
                    {
                        check.Fix();
                        RefreshChecks();
                        GUIUtility.ExitGUI();
                    }
                }

                Rect label = GameCoreEditorUI.TakeLeft(ref row, Mathf.Min(260f, row.width * 0.45f));
                GUI.Label(label, check.Label, GameCoreEditorUI.RowLabel);
                GUI.Label(row, new GUIContent(check.Detail, check.Detail), GameCoreEditorUI.RowLabelMuted);
            }
        }

        private void RefreshChecks()
        {
            _checks.Clear();
            GameCoreRoot root = UnityEngine.Object.FindFirstObjectByType<GameCoreRoot>(FindObjectsInactive.Include);
            UIRoot uiRoot = UnityEngine.Object.FindFirstObjectByType<UIRoot>(FindObjectsInactive.Include);
            AppBootstrapper boot = UnityEngine.Object.FindFirstObjectByType<AppBootstrapper>(FindObjectsInactive.Include);
            EventSystem eventSystem = UnityEngine.Object.FindFirstObjectByType<EventSystem>(FindObjectsInactive.Include);

            _checks.Add(new Check
            {
                Label = "GameCoreRoot in scene", Ok = root != null,
                Detail = root != null ? "on '" + root.name + "'" : "Configures every module from one Inspector.",
                FixLabel = "Create", Fix = () => RunSceneSetup(portrait: true)
            });
            _checks.Add(new Check
            {
                Label = "UIRoot in scene", Ok = uiRoot != null,
                Detail = uiRoot != null ? "on '" + uiRoot.name + "'" : "Canvas layers the UI module opens views into.",
                FixLabel = "Create", Fix = () => RunSceneSetup(portrait: true)
            });
            _checks.Add(new Check
            {
                Label = "EventSystem in scene", Ok = eventSystem != null,
                Detail = eventSystem != null ? "on '" + eventSystem.name + "'" : "Without it buttons do not receive clicks.",
                FixLabel = "Create", Fix = () => RunSceneSetup(portrait: true)
            });
            _checks.Add(new Check
            {
                Label = "Bootstrapper in scene", Ok = boot != null,
                Detail = boot != null
                    ? boot.GetType().Name + " on '" + boot.name + "'"
                    : "Your AppBootstrapper subclass starts the framework. Generate one below, then add it to the GameCoreRoot object.",
                FixLabel = root != null ? "Add existing…" : null,
                Fix = root != null ? (Action)(() => ShowAddBootstrapperMenu(root)) : null
            });

            if (root != null)
            {
                _checks.Add(CatalogCheck(root, "_uiCatalog", "UI catalog assigned", "Needed for Core.UI.Open<TView>()."));
                _checks.Add(CatalogCheck(root, "_audioLibrary", "Audio library assigned", "Needed for Core.Audio.Play(\"id\")."));
                _checks.Add(CatalogCheck(root, "_poolCatalog", "Pool catalog assigned", "Needed to prewarm pools and spawn by key."));

                using (var so = new SerializedObject(root))
                {
                    SerializedProperty key = so.FindProperty("_encryptionKey");
                    bool typed = key != null && !string.IsNullOrEmpty(key.stringValue);
                    _checks.Add(new Check
                    {
                        Label = "Save key not stored in scene", Ok = !typed, Optional = true,
                        Detail = typed
                            ? "A passphrase is typed into GameCoreRoot; it ships as plain text. Use an ISaveKeyProvider for release."
                            : "No passphrase is serialized in the scene."
                    });
                }
            }

            string scenePath = EditorSceneManager.GetActiveScene().path;
            bool inBuild = false;
            foreach (EditorBuildSettingsScene s in EditorBuildSettings.scenes)
                if (s.enabled && s.path == scenePath) inBuild = true;
            _checks.Add(new Check
            {
                Label = "Scene in Build Settings", Ok = inBuild, Optional = true,
                Detail = string.IsNullOrEmpty(scenePath) ? "Save the scene first." : (inBuild ? scenePath : "Add it so Core.Scenes can load it by name."),
                FixLabel = string.IsNullOrEmpty(scenePath) ? null : "Add to build",
                Fix = string.IsNullOrEmpty(scenePath) ? null : (Action)(() =>
                {
                    var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes) { new EditorBuildSettingsScene(scenePath, true) };
                    EditorBuildSettings.scenes = list.ToArray();
                    SetStatus("Added " + scenePath + " to Build Settings.", MessageType.Info);
                })
            });
        }

        private Check CatalogCheck(GameCoreRoot root, string property, string label, string why)
        {
            using (var so = new SerializedObject(root))
            {
                SerializedProperty prop = so.FindProperty(property);
                UnityEngine.Object value = prop != null ? prop.objectReferenceValue : null;
                return new Check
                {
                    Label = label, Ok = value != null, Optional = true,
                    Detail = value != null ? AssetDatabase.GetAssetPath(value) : why,
                    FixLabel = "Create & assign", Fix = CreateAndAssignConfigs
                };
            }
        }

        private void ShowAddBootstrapperMenu(GameCoreRoot root)
        {
            var menu = new GenericMenu();
            int count = 0;
            foreach (Type type in TypeCache.GetTypesDerivedFrom<AppBootstrapper>())
            {
                if (type.IsAbstract) continue;
                Type captured = type;
                menu.AddItem(new GUIContent(type.FullName.Replace('.', '/')), false, () =>
                {
                    Undo.AddComponent(root.gameObject, captured);
                    SetStatus("Added " + captured.Name + " to '" + root.name + "'.", MessageType.Info);
                    RefreshChecks();
                });
                count++;
            }
            if (count == 0) menu.AddDisabledItem(new GUIContent("No AppBootstrapper subclass in the project yet — generate one below"));
            menu.ShowAsContext();
        }

        private void RunSceneSetup(bool portrait)
        {
            if (portrait) GameCoreQuickSetup.SetupPortraitScene();
            else GameCoreQuickSetup.SetupLandscapeScene();
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            RefreshChecks();
            SetStatus("Scene set up (" + (portrait ? "portrait" : "landscape") + "). Existing objects were kept.", MessageType.Info);
        }

        // ---------------------------------------------------------------- configs

        private void DrawConfigs()
        {
            EditorGUILayout.BeginHorizontal();
            _configFolder = EditorGUILayout.TextField(new GUIContent("Config folder", "Where the catalog assets are created."), _configFolder);
            if (GUILayout.Button("…", GUILayout.Width(26f))) PickFolder(ref _configFolder, PrefsConfigFolder);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Create missing catalogs & assign to GameCoreRoot",
                    "Creates UICatalogSO, AudioLibrarySO and PoolCatalogSO in the config folder (existing assets are reused) and assigns them to the scene's GameCoreRoot.")))
                CreateAndAssignConfigs();
            if (GUILayout.Button(new GUIContent("Create project folders", "Creates the starter folder layout under " + ProjectRoot() + "."), GUILayout.Width(170f)))
                CreateProjectFolders();
            EditorGUILayout.EndHorizontal();
            GUILayout.Label("Nothing is overwritten: an existing catalog of the same type anywhere in the project is assigned instead of creating a new one.",
                GameCoreEditorUI.WrapMini);
        }

        private string ProjectRoot()
        {
            string folder = (_scriptsFolder ?? "Assets").Replace('\\', '/').TrimEnd('/');
            int slash = folder.LastIndexOf('/');
            return slash > 0 ? folder.Substring(0, slash) : "Assets";
        }

        private void CreateProjectFolders()
        {
            string root = ProjectRoot();
            string[] folders =
            {
                root + "/Scripts/Boot", root + "/Scripts/Services", root + "/Scripts/UI", root + "/Scripts/Events", root + "/Scripts/Data",
                root + "/Configs", root + "/Prefabs/UI", root + "/Prefabs/Pool", root + "/Audio", root + "/Scenes"
            };
            int created = 0;
            foreach (string folder in folders)
            {
                if (Directory.Exists(folder)) continue;
                Directory.CreateDirectory(folder);
                created++;
            }
            AssetDatabase.Refresh();
            SetStatus(created == 0 ? "All starter folders already exist under " + root + "." : "Created " + created + " folder(s) under " + root + ".", MessageType.Info);
        }

        private void CreateAndAssignConfigs()
        {
            GameCoreRoot root = UnityEngine.Object.FindFirstObjectByType<GameCoreRoot>(FindObjectsInactive.Include);
            if (root == null)
            {
                SetStatus("There is no GameCoreRoot in the open scene. Use \"Set up scene\" first.", MessageType.Warning);
                return;
            }
            if (!IsAssetsFolder(_configFolder))
            {
                SetStatus("The config folder must be inside Assets.", MessageType.Warning);
                return;
            }

            var created = new List<string>();
            using (var so = new SerializedObject(root))
            {
                AssignOrCreate<UICatalogSO>(so, "_uiCatalog", "UICatalog.asset", created);
                AssignOrCreate<AudioLibrarySO>(so, "_audioLibrary", "AudioLibrary.asset", created);
                AssignOrCreate<PoolCatalogSO>(so, "_poolCatalog", "PoolCatalog.asset", created);
                so.ApplyModifiedProperties();
            }
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(root.gameObject.scene);
            RefreshChecks();
            SetStatus(created.Count == 0 ? "Catalogs were already assigned." : "Assigned: " + string.Join(", ", created) + ".", MessageType.Info);
        }

        private void AssignOrCreate<T>(SerializedObject so, string property, string fileName, List<string> report) where T : ScriptableObject
        {
            SerializedProperty prop = so.FindProperty(property);
            if (prop == null || prop.objectReferenceValue != null) return;

            T asset = null;
            string[] guids = AssetDatabase.FindAssets("t:" + typeof(T).Name);
            if (guids.Length > 0)
                asset = AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guids[0]));

            if (asset == null)
            {
                Directory.CreateDirectory(_configFolder);
                string path = AssetDatabase.GenerateUniqueAssetPath(_configFolder.TrimEnd('/') + "/" + fileName);
                asset = ScriptableObject.CreateInstance<T>();
                AssetDatabase.CreateAsset(asset, path);
                report.Add(path + " (new)");
            }
            else
            {
                report.Add(AssetDatabase.GetAssetPath(asset) + " (existing)");
            }
            prop.objectReferenceValue = asset;
        }

        // ---------------------------------------------------------------- generators

        private void DrawGenerators()
        {
            EditorGUI.BeginChangeCheck();
            _namespace = EditorGUILayout.TextField(new GUIContent("Namespace", "Namespace of every generated class."), _namespace);
            EditorGUILayout.BeginHorizontal();
            _scriptsFolder = EditorGUILayout.TextField(new GUIContent("Scripts folder", "Generated files go into sub-folders of this folder."), _scriptsFolder);
            if (GUILayout.Button("…", GUILayout.Width(26f))) PickFolder(ref _scriptsFolder, PrefsScriptsFolder);
            EditorGUILayout.EndHorizontal();
            if (EditorGUI.EndChangeCheck())
            {
                EditorPrefs.SetString(PrefsNamespace, _namespace ?? "");
                EditorPrefs.SetString(PrefsScriptsFolder, _scriptsFolder ?? "");
            }

            GUILayout.Space(4f);
            GeneratorRow("Bootstrapper", ref _bootstrapperName, "Boot", "Starts the framework: registers your services and runs your first code.",
                name => BuildBootstrapperSource(name, _namespace));
            GeneratorRow("Save data class", ref _saveDataName, "Data", "A serializable class with a Core.Storage load/save example.",
                name => BuildSaveDataSource(name, _namespace));

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Service", "A plain C# class the container creates and injects."), GUILayout.Width(110f));
            _serviceName = EditorGUILayout.TextField(_serviceName);
            _serviceTicks = GUILayout.Toggle(_serviceTicks, new GUIContent("Ticks", "Implement ITickable so the container calls Tick every frame."), EditorStyles.miniButton, GUILayout.Width(50f));
            if (GUILayout.Button("Create", GUILayout.Width(70f)))
                WriteGenerated(_serviceName, "Services", name => BuildServiceSource(name, _namespace, _serviceTicks));
            EditorGUILayout.EndHorizontal();

            GUILayout.Label("Views and presenters are created in the UI Views tool; events in the Events tool. Existing files are never overwritten.",
                GameCoreEditorUI.WrapMini);
        }

        private void GeneratorRow(string label, ref string name, string subFolder, string tooltip, Func<string, string> build)
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent(label, tooltip), GUILayout.Width(110f));
            name = EditorGUILayout.TextField(name);
            if (GUILayout.Button("Create", GUILayout.Width(70f)))
                WriteGenerated(name, subFolder, build);
            EditorGUILayout.EndHorizontal();
        }

        private void WriteGenerated(string rawName, string subFolder, Func<string, string> build)
        {
            string name = MakeClassName(rawName);
            if (name == null)
            {
                SetStatus("Enter a class name that starts with a letter.", MessageType.Warning);
                return;
            }
            if (!IsAssetsFolder(_scriptsFolder))
            {
                SetStatus("The scripts folder must be inside Assets.", MessageType.Warning);
                return;
            }

            string folder = _scriptsFolder.Replace('\\', '/').TrimEnd('/') + "/" + subFolder;
            string path = folder + "/" + name + ".cs";
            if (File.Exists(path))
            {
                SetStatus(path + " already exists; nothing was written.", MessageType.Warning);
                EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<MonoScript>(path));
                return;
            }

            Directory.CreateDirectory(folder);
            File.WriteAllText(path, build(name), new UTF8Encoding(false));
            AssetDatabase.ImportAsset(path);
            EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<MonoScript>(path));
            SetStatus("Created " + path + ".", MessageType.Info);
        }

        /// <summary>Letters, digits and underscores only, first letter upper-cased. Null when nothing usable is left or it starts with a digit.</summary>
        public static string MakeClassName(string raw)
        {
            string name = Regex.Replace(raw ?? "", @"[^A-Za-z0-9_]", "");
            if (name.Length == 0 || char.IsDigit(name[0])) return null;
            return char.ToUpperInvariant(name[0]) + name.Substring(1);
        }

        /// <summary>Turns a product name into a namespace ("My Cool Game!" -> "MyCoolGame"); falls back to "Game".</summary>
        public static string MakeDefaultNamespace(string productName)
        {
            var sb = new StringBuilder();
            bool upper = true;
            foreach (char c in productName ?? "")
            {
                if (char.IsLetterOrDigit(c) || c == '_')
                {
                    sb.Append(upper ? char.ToUpperInvariant(c) : c);
                    upper = false;
                }
                else upper = true;
            }
            if (sb.Length == 0 || char.IsDigit(sb[0])) return "Game";
            return sb.ToString();
        }

        public static string BuildBootstrapperSource(string className, string ns)
        {
            var b = new SourceBuilder(ns, "System.Threading", "Cysharp.Threading.Tasks", "GameCore.Abstractions", "GameCore.Kernel", "UnityEngine");
            b.Line("/// <summary>");
            b.Line("/// Add this component to the GameCoreRoot object. It runs once when the scene starts:");
            b.Line("/// ConfigureRoot registers your own services, OnBootCompletedAsync is your first game code.");
            b.Line("/// </summary>");
            b.Line("public sealed class " + className + " : AppBootstrapper");
            b.Open();
            b.Line("protected override void ConfigureRoot(ServiceContainer container)");
            b.Open();
            b.Line("// Modules configured on GameCoreRoot (storage, audio, pooling, UI, ...) are installed for you.");
            b.Line("// Register your own services here; constructor dependencies are resolved automatically:");
            b.Line("// container.Register<ScoreService>();");
            b.Close();
            b.Line();
            b.Line("protected override UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)");
            b.Open();
            b.Line("// Every service exists and is initialized. Start the game from here:");
            b.Line("// Core.UI.Open<MainMenuView>();");
            b.Line("// Core.Audio.PlayMusic(\"menu\");");
            b.Line("Debug.Log(\"[" + className + "] Boot completed.\");");
            b.Line("return UniTask.CompletedTask;");
            b.Close();
            b.Close();
            return b.ToString();
        }

        public static string BuildSaveDataSource(string className, string ns)
        {
            string key = ToSnakeCase(className);
            var b = new SourceBuilder(ns, "System");
            b.Line("/// <summary>");
            b.Line("/// Plain data saved through Core.Storage. Public fields are written to the save file.");
            b.Line("/// Load:  var save = await Core.Storage.LoadAsync(" + className + ".Key, new " + className + "());");
            b.Line("/// Save:  await Core.Storage.SaveAsync(" + className + ".Key, save);");
            b.Line("/// </summary>");
            b.Line("[Serializable]");
            b.Line("public sealed class " + className);
            b.Open();
            b.Line("public const string Key = \"" + key + "\";");
            b.Line();
            b.Line("public int Level = 1;");
            b.Line("public int Coins;");
            b.Close();
            return b.ToString();
        }

        public static string BuildServiceSource(string className, string ns, bool ticks)
        {
            var b = new SourceBuilder(ns, "GameCore.Kernel");
            b.Line("/// <summary>");
            b.Line("/// Plain C# service. Register it in your bootstrapper: container.Register<" + className + ">();");
            b.Line("/// Use it anywhere: Core.Get<" + className + ">(), or take it as a constructor parameter of another service.");
            b.Line("/// </summary>");
            b.Line("public sealed class " + className + (ticks ? " : ITickable" : ""));
            b.Open();
            b.Line("private readonly IEventBus _events;");
            b.Line();
            b.Line("public " + className + "(IEventBus events)");
            b.Open();
            b.Line("_events = events;");
            b.Close();
            if (ticks)
            {
                b.Line();
                b.Line("// Called every frame by the container: no MonoBehaviour.Update needed.");
                b.Line("public void Tick(float deltaTime)");
                b.Open();
                b.Close();
            }
            b.Close();
            return b.ToString();
        }

        public static string ToSnakeCase(string pascal)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < (pascal ?? "").Length; i++)
            {
                char c = pascal[i];
                if (char.IsUpper(c) && i > 0 && !char.IsUpper(pascal[i - 1])) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>Tiny indented writer so the templates stay readable and the namespace block is optional.</summary>
        private sealed class SourceBuilder
        {
            private readonly StringBuilder _sb = new StringBuilder(1024);
            private readonly bool _hasNamespace;
            private int _indent;

            public SourceBuilder(string ns, params string[] usings)
            {
                foreach (string u in usings) _sb.Append("using ").Append(u).Append(";\n");
                _sb.Append('\n');
                _hasNamespace = !string.IsNullOrWhiteSpace(ns);
                if (_hasNamespace)
                {
                    _sb.Append("namespace ").Append(ns.Trim()).Append("\n{\n");
                    _indent = 1;
                }
            }

            public void Line(string text = "")
            {
                if (text.Length > 0) _sb.Append(' ', _indent * 4).Append(text);
                _sb.Append('\n');
            }

            public void Open() { Line("{"); _indent++; }
            public void Close() { _indent--; Line("}"); }

            public override string ToString() => _hasNamespace ? _sb + "}\n" : _sb.ToString();
        }

        // ---------------------------------------------------------------- packages

        private void DrawPackages()
        {
            for (int i = 0; i < KnownPackages.Length; i++)
            {
                PackageRow package = KnownPackages[i];
                bool installed = package.InstalledVersion != null;
                Rect row = GameCoreEditorUI.PlainRow(i, 24f);
                Rect pill = GameCoreEditorUI.TakeLeft(ref row, 86f);
                GameCoreEditorUI.Pill(GameCoreEditorUI.Inset(pill, 6f, 0f), installed ? "v" + package.InstalledVersion : "NOT INSTALLED",
                    installed ? GameCoreEditorUI.Good : GameCoreEditorUI.Neutral);

                if (!installed)
                {
                    Rect button = GameCoreEditorUI.TakeRight(ref row, 90f);
                    using (new EditorGUI.DisabledScope(_addRequest != null))
                    {
                        if (GUI.Button(GameCoreEditorUI.Inset(button, 4f, 2f), _addingName == package.Name ? "Installing…" : "Install", EditorStyles.miniButton))
                            Install(package);
                    }
                }

                Rect label = GameCoreEditorUI.TakeLeft(ref row, 170f);
                GUI.Label(label, package.Name, GameCoreEditorUI.RowLabel);
                GUI.Label(row, new GUIContent(package.Purpose, package.Id + "\n" + package.Url), GameCoreEditorUI.RowLabelMuted);
            }
            GUILayout.Label("Install adds the package to Packages/manifest.json through the Unity Package Manager (git URL for the GameCore packages and UniTask).",
                GameCoreEditorUI.WrapMini);
        }

        private void RefreshPackages()
        {
            var installed = new Dictionary<string, string>();
            try
            {
                foreach (UnityEditor.PackageManager.PackageInfo info in UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages())
                    installed[info.name] = info.version;
            }
            catch (Exception ex)
            {
                SetStatus("Could not read the package list: " + ex.Message, MessageType.Warning);
            }
            foreach (PackageRow package in KnownPackages)
                package.InstalledVersion = installed.TryGetValue(package.Id, out string version) ? version : null;
        }

        private void Install(PackageRow package)
        {
            if (!EditorUtility.DisplayDialog("Install " + package.Name,
                    "Add this package to the project?\n\n" + package.Id + "\n" + package.Url + "\n\nUnity will download it and recompile.",
                    "Install", "Cancel"))
                return;

            _addingName = package.Name;
            _addRequest = Client.Add(package.Url);
            EditorApplication.update += PollAddRequest;
            SetStatus("Installing " + package.Name + "…", MessageType.Info);
        }

        private void PollAddRequest()
        {
            if (_addRequest == null || !_addRequest.IsCompleted) return;
            EditorApplication.update -= PollAddRequest;
            if (_addRequest.Status == StatusCode.Success)
                SetStatus("Installed " + _addingName + " " + _addRequest.Result.version + ".", MessageType.Info);
            else
                SetStatus("Could not install " + _addingName + ": " + (_addRequest.Error != null ? _addRequest.Error.message : "unknown error"), MessageType.Error);
            _addRequest = null;
            _addingName = null;
            RefreshPackages();
            GameCoreEditorUI.Repaint();
        }

        // ---------------------------------------------------------------- tools

        private void DrawTools()
        {
            float width = Mathf.Max(300f, GameCoreEditorUI.PaneWidth - 40f);
            int perRow = Mathf.Clamp((int)(width / 170f), 2, 5);
            string[,] tools =
            {
                { "Storage (Save Data)", "core.storage" }, { "Audio", "core.audio" }, { "Pools", "core.pool" },
                { "UI Views", "core.ui" }, { "Events", "core.events" }, { "Data Tables & Baker", "prod.data" },
                { "Performance & Tiers", "prod.performance" }, { "Architecture Guard", "core.archguard" }
            };

            int count = tools.GetLength(0);
            for (int i = 0; i < count; i += perRow)
            {
                EditorGUILayout.BeginHorizontal();
                for (int j = i; j < Mathf.Min(i + perRow, count); j++)
                {
                    if (GUILayout.Button(tools[j, 0], GUILayout.Height(26f)))
                        GameCoreDashboardWindow.Open(tools[j, 1]);
                }
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Open persistent data folder")) EditorUtility.RevealInFinder(Application.persistentDataPath);
            if (GUILayout.Button("Unity Package Manager")) EditorApplication.ExecuteMenuItem("Window/Package Management/Package Manager");
            EditorGUILayout.EndHorizontal();
        }

        // ---------------------------------------------------------------- helpers

        private static bool IsAssetsFolder(string folder)
        {
            string f = (folder ?? "").Replace('\\', '/');
            return f == "Assets" || f.StartsWith("Assets/", StringComparison.Ordinal);
        }

        private void PickFolder(ref string folder, string prefsKey)
        {
            string picked = EditorUtility.OpenFolderPanel("Choose a folder inside Assets", Application.dataPath, "");
            if (string.IsNullOrEmpty(picked)) return;
            picked = picked.Replace('\\', '/');
            if (!picked.StartsWith(Application.dataPath, StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Choose a folder inside this project's Assets folder.", MessageType.Warning);
                return;
            }
            folder = "Assets" + picked.Substring(Application.dataPath.Length);
            EditorPrefs.SetString(prefsKey, folder);
            GUI.FocusControl(null);
        }

        private void SetStatus(string message, MessageType type)
        {
            _status = message;
            _statusType = type;
        }

        [MenuItem("GameCore/Setup && Generators", false, 2)]
        private static void OpenTab() => GameCoreDashboardWindow.Open("core.setup");
    }
}
#endif
