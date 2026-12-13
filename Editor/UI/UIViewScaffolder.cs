#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using GameCore.Abstractions;
using GameCore.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace GameCore.Editor.UITools
{
    /// <summary>Everything the "Create View" flow needs to know. Plain data, safe to serialize to JSON.</summary>
    [Serializable]
    public sealed class ViewScaffoldOptions
    {
        /// <summary>Base name without the "View" suffix, e.g. "Shop".</summary>
        public string Name = "Shop";
        public string Namespace = "Game.UI";
        public UILayer Layer = UILayer.Popup;
        public bool CreatePresenter = true;
        public bool CreateModel = false;
        public bool UseBackdrop = true;
        public bool CloseOnBackdropClick = false;
        public bool AddCloseButton = true;
        /// <summary>Folder inside Assets; the token &lt;Name&gt; is replaced by <see cref="Name"/>.</summary>
        public string ScriptsFolder = UIViewScaffolder.DefaultScriptsFolder;
        /// <summary>Folder inside Assets; the token &lt;Name&gt; is replaced by <see cref="Name"/>.</summary>
        public string PrefabsFolder = UIViewScaffolder.DefaultPrefabsFolder;
        public bool AddToCatalog = true;
        public string CatalogGuid = "";

        public string ViewClassName => Name + "View";
        public string PresenterClassName => Name + "Presenter";
        public string ModelClassName => Name + "Model";
        /// <summary>The model type used in generated code: "&lt;Name&gt;Model" or "object".</summary>
        public string ModelTypeName => CreateModel ? ModelClassName : "object";
        public string ViewFullName => string.IsNullOrEmpty(Namespace) ? ViewClassName : Namespace + "." + ViewClassName;
    }

    /// <summary>The second half of a "Create view" run, kept in SessionState while Unity recompiles the new scripts.</summary>
    [Serializable]
    public sealed class PendingViewJob
    {
        public string ViewFullName;
        public string ViewClassName;
        public string PrefabPath;
        public int Layer;
        public bool UseBackdrop;
        public bool CloseOnBackdropClick;
        public bool AddCloseButton;
        public string CatalogGuid;
        public string LastError;
    }

    /// <summary>
    /// Code templates and the two-phase "Create view" job: write scripts, let Unity recompile, then build the
    /// prefab from the freshly compiled view type and register it in the UI catalog.
    /// </summary>
    public static class UIViewScaffolder
    {
        public const string DefaultScriptsFolder = "Assets/Scripts/UI/<Name>";
        public const string DefaultPrefabsFolder = "Assets/Prefabs/UI";
        public const string DefaultNamespace = "Game.UI";

        private const string JobKey = "GameCore.UI.PendingViewJob";
        private const string ResultKey = "GameCore.UI.LastScaffoldResult";

        private static PendingViewJob s_Job;
        private static bool s_JobLoaded;

        // ---------------------------------------------------------------- names

        /// <summary>Strips everything that is not a letter, digit or underscore, then a trailing "View" (unless that is the whole name).</summary>
        public static string SanitizeName(string raw)
        {
            string name = Regex.Replace(raw ?? "", @"[^A-Za-z0-9_]", "");
            if (name.EndsWith("View", StringComparison.Ordinal) && name.Length > 4)
                name = name.Substring(0, name.Length - 4);
            return name;
        }

        /// <summary>Returns a message when <paramref name="baseName"/> cannot be used as a class name prefix, otherwise null.</summary>
        public static string ValidateName(string baseName)
        {
            if (string.IsNullOrEmpty(baseName)) return "Enter a name, for example \"Shop\" (creates ShopView).";
            if (!char.IsLetter(baseName[0]) && baseName[0] != '_') return "The name must start with a letter.";
            return null;
        }

        /// <summary>Keeps letters, digits, underscores and dots; trims stray dots. Empty input becomes "Game.UI".</summary>
        public static string SanitizeNamespace(string raw)
        {
            string ns = Regex.Replace(raw ?? "", @"[^A-Za-z0-9_.]", "");
            ns = Regex.Replace(ns, @"\.{2,}", ".").Trim('.');
            return ns.Length == 0 ? DefaultNamespace : ns;
        }

        /// <summary>Replaces the &lt;Name&gt; token, normalizes slashes and removes a trailing slash.</summary>
        public static string ResolveFolder(string pattern, string name)
        {
            string folder = (pattern ?? "").Trim().Replace("<Name>", name ?? "").Replace('\\', '/');
            while (folder.EndsWith("/", StringComparison.Ordinal)) folder = folder.Substring(0, folder.Length - 1);
            return folder;
        }

        private static bool IsInsideAssets(string folder)
        {
            return folder == "Assets" || folder.StartsWith("Assets/", StringComparison.Ordinal);
        }

        /// <summary>Returns the first reason these options cannot be scaffolded (bad name, namespace or folder), otherwise null.</summary>
        public static string Validate(ViewScaffoldOptions o)
        {
            if (o == null) return "No options.";
            string nameError = ValidateName(o.Name);
            if (nameError != null) return nameError;

            string[] segments = (o.Namespace ?? "").Split('.');
            for (int i = 0; i < segments.Length; i++)
            {
                string s = segments[i];
                if (s.Length == 0 || (!char.IsLetter(s[0]) && s[0] != '_') || Regex.IsMatch(s, @"[^A-Za-z0-9_]"))
                    return "'" + o.Namespace + "' is not a valid C# namespace (example: Game.UI).";
            }

            if (!IsInsideAssets(ResolveFolder(o.ScriptsFolder, o.Name))) return "The scripts folder must be inside Assets.";
            if (!IsInsideAssets(ResolveFolder(o.PrefabsFolder, o.Name))) return "The prefabs folder must be inside Assets.";
            return null;
        }

        // ---------------------------------------------------------------- output files

        /// <summary>Asset paths of the scripts that will be written (view, then presenter and model when enabled).</summary>
        public static List<string> ListScriptFiles(ViewScaffoldOptions o)
        {
            var files = new List<string>(3);
            string folder = ResolveFolder(o.ScriptsFolder, o.Name);
            files.Add(folder + "/" + o.ViewClassName + ".cs");
            if (o.CreatePresenter) files.Add(folder + "/" + o.PresenterClassName + ".cs");
            if (o.CreateModel) files.Add(folder + "/" + o.ModelClassName + ".cs");
            return files;
        }

        /// <summary>Asset path of the prefab that is built after the scripts compiled.</summary>
        public static string GetPrefabPath(ViewScaffoldOptions o)
        {
            return ResolveFolder(o.PrefabsFolder, o.Name) + "/" + o.ViewClassName + ".prefab";
        }

        /// <summary>Every asset path a "Create view" run produces: the scripts followed by the prefab.</summary>
        public static List<string> ListOutputFiles(ViewScaffoldOptions o)
        {
            List<string> files = ListScriptFiles(o);
            files.Add(GetPrefabPath(o));
            return files;
        }

        /// <summary>The output files that already exist on disk. A run never overwrites; it refuses while this list is not empty.</summary>
        public static List<string> FindConflicts(ViewScaffoldOptions o)
        {
            var conflicts = new List<string>();
            List<string> files = ListOutputFiles(o);
            for (int i = 0; i < files.Count; i++)
                if (File.Exists(files[i])) conflicts.Add(files[i]);
            return conflicts;
        }

        // ---------------------------------------------------------------- templates

        /// <summary>
        /// Source of &lt;Name&gt;View. Derives from UIViewBase, or from UIViewBase&lt;Model&gt; when a model is requested without a presenter.
        /// </summary>
        public static string BuildViewSource(ViewScaffoldOptions o)
        {
            bool modelInView = o.CreateModel && !o.CreatePresenter;
            bool closesItself = o.AddCloseButton && !o.CreatePresenter;
            string view = o.ViewClassName;

            var sb = new StringBuilder(2048);
            if (o.AddCloseButton) sb.AppendLine("using System;");
            if (modelInView)
            {
                sb.AppendLine("using System.Threading;");
                sb.AppendLine("using Cysharp.Threading.Tasks;");
            }
            sb.AppendLine("using GameCore.UI;");
            sb.AppendLine("using UnityEngine;");
            if (o.AddCloseButton) sb.AppendLine("using UnityEngine.UI;");
            sb.AppendLine();
            sb.AppendLine("namespace " + o.Namespace);
            sb.AppendLine("{");
            sb.AppendLine("    // " + view + " sits on the root of the " + view + " prefab (layer: " + o.Layer + ").");
            sb.AppendLine("    // The prefab must be listed in the UICatalogSO that GameCoreRoot uses.");
            if (o.CreatePresenter)
            {
                sb.AppendLine("    // Register its presenter once at boot:");
                sb.AppendLine("    //     Core.UI.BindPresenter<" + view + ", " + o.PresenterClassName + ">();");
            }
            sb.AppendLine("    // Open it with:");
            sb.AppendLine(o.CreateModel
                ? "    //     Core.UI.Open<" + view + ">(new " + o.ModelClassName + " { Title = \"Hello\" });"
                : "    //     Core.UI.Open<" + view + ">();");
            sb.AppendLine("    public sealed class " + view + " : " + (modelInView ? "UIViewBase<" + o.ModelClassName + ">" : "UIViewBase"));
            sb.AppendLine("    {");
            if (o.AddCloseButton)
            {
                sb.AppendLine("        [SerializeField] private Button _closeButton;");
                sb.AppendLine();
                sb.AppendLine("        /// <summary>Raised when the close button is clicked.</summary>");
                sb.AppendLine("        public event Action CloseClicked;");
                sb.AppendLine();
                sb.AppendLine("        private void Awake()");
                sb.AppendLine("        {");
                sb.AppendLine("            if (_closeButton != null)");
                sb.AppendLine("                _closeButton.onClick.AddListener(HandleCloseClicked);");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        private void HandleCloseClicked()");
                sb.AppendLine("        {");
                sb.AppendLine("            CloseClicked?.Invoke();");
                if (closesItself)
                    sb.AppendLine("            GameCore.Core.UI.Close<" + view + ">();");
                sb.AppendLine("        }");
                sb.AppendLine();
            }
            if (modelInView)
            {
                sb.AppendLine("        protected override UniTask OnBindAsync(" + o.ModelClassName + " model, CancellationToken ct)");
                sb.AppendLine("        {");
                sb.AppendLine("            // Fill the widgets from the model here. The model is null when the view is opened without one.");
                sb.AppendLine("            return UniTask.CompletedTask;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }
            sb.AppendLine("        protected override void OnShown() { }");
            sb.AppendLine();
            sb.AppendLine("        protected override void OnHidden() { }");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        /// <summary>Source of &lt;Name&gt;Presenter : UIPresenterBase&lt;&lt;Name&gt;View, Model-or-object&gt;.</summary>
        public static string BuildPresenterSource(ViewScaffoldOptions o)
        {
            string view = o.ViewClassName;
            string presenter = o.PresenterClassName;
            string model = o.ModelTypeName;

            var sb = new StringBuilder(2048);
            sb.AppendLine("using System.Threading;");
            sb.AppendLine("using Cysharp.Threading.Tasks;");
            if (o.AddCloseButton) sb.AppendLine("using GameCore.Abstractions;");
            sb.AppendLine("using GameCore.UI;");
            sb.AppendLine();
            sb.AppendLine("namespace " + o.Namespace);
            sb.AppendLine("{");
            sb.AppendLine("    // Logic for " + view + ". Register it once at boot (for example in your AppBootstrapper):");
            sb.AppendLine("    //     Core.UI.BindPresenter<" + view + ", " + presenter + ">();");
            sb.AppendLine("    // Then open the view from anywhere:");
            sb.AppendLine(o.CreateModel
                ? "    //     Core.UI.Open<" + view + ">(new " + o.ModelClassName + " { Title = \"Hello\" });"
                : "    //     Core.UI.Open<" + view + ">();");
            sb.AppendLine("    // Constructor parameters are resolved from the DI container.");
            sb.AppendLine("    public sealed class " + presenter + " : UIPresenterBase<" + view + ", " + model + ">");
            sb.AppendLine("    {");
            if (o.AddCloseButton)
            {
                sb.AppendLine("        private readonly IUIService _ui;");
                sb.AppendLine();
                sb.AppendLine("        public " + presenter + "(IUIService ui) => _ui = ui;");
                sb.AppendLine();
            }
            sb.AppendLine("        protected override UniTask OnOpenAsync(" + model + " model, CancellationToken ct)");
            sb.AppendLine("        {");
            if (o.CreateModel)
                sb.AppendLine("            // model is null when the view is opened without one.");
            if (o.AddCloseButton)
                sb.AppendLine("            View.CloseClicked += HandleClose;");
            sb.AppendLine("            return UniTask.CompletedTask;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        protected override void OnClose()");
            sb.AppendLine("        {");
            if (o.AddCloseButton)
                sb.AppendLine("            if (View != null) View.CloseClicked -= HandleClose;");
            sb.AppendLine("        }");
            if (o.AddCloseButton)
            {
                sb.AppendLine();
                sb.AppendLine("        private void HandleClose() => _ui.Close<" + view + ">();");
            }
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        /// <summary>Source of the plain &lt;Name&gt;Model data class.</summary>
        public static string BuildModelSource(ViewScaffoldOptions o)
        {
            var sb = new StringBuilder(512);
            sb.AppendLine("namespace " + o.Namespace);
            sb.AppendLine("{");
            sb.AppendLine("    // Data handed to " + o.ViewClassName + ":");
            sb.AppendLine("    //     Core.UI.Open<" + o.ViewClassName + ">(new " + o.ModelClassName + " { Title = \"Hello\" });");
            sb.AppendLine("    public sealed class " + o.ModelClassName);
            sb.AppendLine("    {");
            sb.AppendLine("        public string Title;");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        // ---------------------------------------------------------------- job state

        /// <summary>The job waiting for a script reload, or null.</summary>
        public static PendingViewJob PendingJob
        {
            get
            {
                if (!s_JobLoaded)
                {
                    s_JobLoaded = true;
                    string json = SessionState.GetString(JobKey, "");
                    s_Job = null;
                    if (!string.IsNullOrEmpty(json))
                    {
                        try { s_Job = JsonUtility.FromJson<PendingViewJob>(json); }
                        catch (Exception) { s_Job = null; }
                    }
                }
                return s_Job;
            }
        }

        private static void SaveJob(PendingViewJob job)
        {
            s_Job = job;
            s_JobLoaded = true;
            SessionState.SetString(JobKey, job != null ? JsonUtility.ToJson(job) : "");
        }

        /// <summary>Forgets the pending job. Scripts that were already written stay on disk.</summary>
        public static void CancelPendingJob()
        {
            SaveJob(null);
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }

        /// <summary>Returns the message of the last finished job once (so a tool recreated after the reload can show it).</summary>
        public static string ConsumeLastResult()
        {
            string result = SessionState.GetString(ResultKey, "");
            if (!string.IsNullOrEmpty(result)) SessionState.EraseString(ResultKey);
            return result;
        }

        /// <summary>Why the pending job has not finished yet, phrased for the user. Null when there is no job.</summary>
        public static string DescribePendingJob()
        {
            PendingViewJob job = PendingJob;
            if (job == null) return null;
            if (EditorApplication.isCompiling)
                return "Compiling scripts… the prefab for " + job.ViewClassName + " is built as soon as they are ready.";
            if (!string.IsNullOrEmpty(job.LastError))
                return "Prefab for " + job.ViewClassName + " not built yet: " + job.LastError;
            if (EditorUtility.scriptCompilationFailed)
                return "Prefab for " + job.ViewClassName + " not built yet: the scripts do not compile. Fix the Console errors, then press Retry.";
            return "Prefab for " + job.ViewClassName + " not built yet: the class " + job.ViewFullName + " was not found. Press Retry once the scripts compiled.";
        }

        // ---------------------------------------------------------------- phase 1: scripts

        /// <summary>
        /// Writes the scripts, stores the pending job and refreshes the AssetDatabase (which recompiles).
        /// Returns false and writes nothing when the options are invalid or any output file already exists.
        /// </summary>
        public static bool Begin(ViewScaffoldOptions o, out string message)
        {
            message = Validate(o);
            if (message != null) return false;

            if (PendingJob != null)
            {
                message = "Another view (" + PendingJob.ViewClassName + ") is still waiting for its prefab. Retry or cancel it first.";
                return false;
            }
            if (EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                message = "Wait until Unity finished compiling and is not in Play Mode.";
                return false;
            }

            List<string> conflicts = FindConflicts(o);
            if (conflicts.Count > 0)
            {
                message = "Nothing written. Already exists: " + string.Join(", ", conflicts);
                return false;
            }
            if (ResolveViewType(o.ViewFullName, fullNameOnly: true) != null)
            {
                message = "Nothing written. A class named " + o.ViewFullName + " already exists in this project.";
                return false;
            }

            string scriptsFolder = ResolveFolder(o.ScriptsFolder, o.Name);
            int written = 0;
            try
            {
                Directory.CreateDirectory(scriptsFolder);
                Directory.CreateDirectory(ResolveFolder(o.PrefabsFolder, o.Name));

                File.WriteAllText(scriptsFolder + "/" + o.ViewClassName + ".cs", BuildViewSource(o));
                written++;
                if (o.CreatePresenter)
                {
                    File.WriteAllText(scriptsFolder + "/" + o.PresenterClassName + ".cs", BuildPresenterSource(o));
                    written++;
                }
                if (o.CreateModel)
                {
                    File.WriteAllText(scriptsFolder + "/" + o.ModelClassName + ".cs", BuildModelSource(o));
                    written++;
                }
            }
            catch (Exception ex)
            {
                message = "Could not write the scripts: " + ex.Message;
                if (written > 0) AssetDatabase.Refresh();
                return false;
            }

            SaveJob(new PendingViewJob
            {
                ViewFullName = o.ViewFullName,
                ViewClassName = o.ViewClassName,
                PrefabPath = GetPrefabPath(o),
                Layer = (int)o.Layer,
                UseBackdrop = o.UseBackdrop,
                CloseOnBackdropClick = o.UseBackdrop && o.CloseOnBackdropClick,
                AddCloseButton = o.AddCloseButton,
                CatalogGuid = o.AddToCatalog ? (o.CatalogGuid ?? "") : "",
                LastError = ""
            });

            AssetDatabase.Refresh();
            message = "Wrote " + written + " script" + (written == 1 ? "" : "s") + " to " + scriptsFolder +
                      ". Compiling… the prefab is created automatically afterwards.";
            return true;
        }

        // ---------------------------------------------------------------- phase 2: prefab

        [UnityEditor.Callbacks.DidReloadScripts]
        private static void OnScriptsReloaded()
        {
            if (string.IsNullOrEmpty(SessionState.GetString(JobKey, ""))) return;
            // Asset work is not safe inside the reload callback itself; run on the next editor tick.
            EditorApplication.delayCall += FinishAfterReload;
        }

        private static void FinishAfterReload()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return; // keep the job; the tab offers Retry
            TryFinishPendingJob();
        }

        /// <summary>
        /// Builds the prefab for the pending job and adds it to the catalog. Returns true when the job finished.
        /// On failure the job is kept and <see cref="PendingViewJob.LastError"/> says why.
        /// </summary>
        public static bool TryFinishPendingJob()
        {
            PendingViewJob job = PendingJob;
            if (job == null) return false;

            if (EditorApplication.isCompiling)
            {
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
                return false;
            }

            Type viewType = ResolveViewType(job.ViewFullName, fullNameOnly: true);
            if (viewType == null)
            {
                job.LastError = EditorUtility.scriptCompilationFailed
                    ? "the scripts do not compile. Fix the Console errors, then press Retry."
                    : "the class " + job.ViewFullName + " was not found after compiling. Check that its script is inside an assembly that references GameCore and UniTask.";
                SaveJob(job);
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
                return false;
            }

            try
            {
                if (File.Exists(job.PrefabPath))
                    throw new InvalidOperationException("a prefab already exists at " + job.PrefabPath + ". Move it away and press Retry, or cancel the pending job.");

                var layer = (UILayer)job.Layer;
                GameObject prefab = BuildPrefab(viewType, job.PrefabPath, layer, job.UseBackdrop, job.CloseOnBackdropClick, job.AddCloseButton);

                string catalogNote = "";
                if (!string.IsNullOrEmpty(job.CatalogGuid))
                {
                    var catalog = AssetDatabase.LoadAssetAtPath<UICatalogSO>(AssetDatabase.GUIDToAssetPath(job.CatalogGuid));
                    if (catalog != null && AddPrefabsToCatalog(catalog, new[] { prefab }) > 0)
                    {
                        AssetDatabase.SaveAssetIfDirty(catalog);
                        catalogNote = " and added it to '" + catalog.name + "'";
                    }
                    else
                    {
                        catalogNote = " (it was NOT added to a catalog: the chosen catalog no longer exists)";
                    }
                }

                SaveJob(null);
                string result = "Created " + job.PrefabPath + " (layer " + layer + ")" + catalogNote + ".";
                SessionState.SetString(ResultKey, result);
                Debug.Log("[GameCore] " + result, prefab);
                Selection.activeObject = prefab;
                EditorGUIUtility.PingObject(prefab);
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
                return true;
            }
            catch (Exception ex)
            {
                job.LastError = ex.Message;
                SaveJob(job);
                Debug.LogWarning("[GameCore] Could not build the prefab for " + job.ViewClassName + ": " + ex.Message);
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
                return false;
            }
        }

        /// <summary>
        /// Builds and saves a view prefab: full-screen root (RectTransform, CanvasGroup, the view component), a centred
        /// 900x600 "Container" panel and, optionally, a "CloseButton" wired into the view's _closeButton field.
        /// Throws when the prefab cannot be saved. Never overwrites an existing file.
        /// </summary>
        public static GameObject BuildPrefab(Type viewType, string prefabPath, UILayer layer, bool useBackdrop, bool closeOnBackdropClick, bool addCloseButton)
        {
            if (viewType == null || !typeof(UIViewBase).IsAssignableFrom(viewType) || viewType.IsAbstract)
                throw new ArgumentException("The view type must be a concrete UIViewBase subclass.", nameof(viewType));
            if (File.Exists(prefabPath))
                throw new InvalidOperationException("a prefab already exists at " + prefabPath + ".");

            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer < 0) uiLayer = 0;

            var root = new GameObject(viewType.Name, typeof(RectTransform), typeof(CanvasGroup));
            try
            {
                root.layer = uiLayer;
                Stretch((RectTransform)root.transform);
                var view = (UIViewBase)root.AddComponent(viewType);

                var container = new GameObject("Container", typeof(RectTransform), typeof(Image));
                container.layer = uiLayer;
                var containerRect = (RectTransform)container.transform;
                containerRect.SetParent(root.transform, false);
                containerRect.anchorMin = new Vector2(0.5f, 0.5f);
                containerRect.anchorMax = new Vector2(0.5f, 0.5f);
                containerRect.pivot = new Vector2(0.5f, 0.5f);
                containerRect.anchoredPosition = Vector2.zero;
                containerRect.sizeDelta = new Vector2(900f, 600f);
                container.GetComponent<Image>().color = new Color(0.13f, 0.15f, 0.19f, 0.97f);

                Button closeButton = null;
                if (addCloseButton)
                {
                    var buttonObject = new GameObject("CloseButton", typeof(RectTransform), typeof(Image), typeof(Button));
                    buttonObject.layer = uiLayer;
                    var buttonRect = (RectTransform)buttonObject.transform;
                    buttonRect.SetParent(containerRect, false);
                    buttonRect.anchorMin = new Vector2(1f, 1f);
                    buttonRect.anchorMax = new Vector2(1f, 1f);
                    buttonRect.pivot = new Vector2(1f, 1f);
                    buttonRect.anchoredPosition = new Vector2(-16f, -16f);
                    buttonRect.sizeDelta = new Vector2(72f, 72f);
                    var buttonImage = buttonObject.GetComponent<Image>();
                    buttonImage.color = new Color(0.80f, 0.26f, 0.24f, 1f);
                    closeButton = buttonObject.GetComponent<Button>();
                    closeButton.targetGraphic = buttonImage;

                    var labelObject = new GameObject("Label", typeof(RectTransform), typeof(Text));
                    labelObject.layer = uiLayer;
                    var labelRect = (RectTransform)labelObject.transform;
                    labelRect.SetParent(buttonRect, false);
                    Stretch(labelRect);
                    var label = labelObject.GetComponent<Text>();
                    label.text = "X";
                    label.alignment = TextAnchor.MiddleCenter;
                    label.fontSize = 36;
                    label.fontStyle = FontStyle.Bold;
                    label.color = Color.white;
                    label.raycastTarget = false;
                    Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                    if (font != null) label.font = font;
                }

                using (var so = new SerializedObject(view))
                {
                    SerializedProperty p = so.FindProperty("_layer");
                    if (p != null) p.intValue = (int)layer;
                    p = so.FindProperty("_useBackdrop");
                    if (p != null) p.boolValue = useBackdrop;
                    p = so.FindProperty("_closeOnBackdropClick");
                    if (p != null) p.boolValue = closeOnBackdropClick;
                    p = so.FindProperty("_closeButton");
                    if (p != null && closeButton != null) p.objectReferenceValue = closeButton;
                    so.ApplyModifiedPropertiesWithoutUndo();
                }

                EnsureAssetFolder(Path.GetDirectoryName(prefabPath));
                GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, prefabPath, out bool success);
                if (!success || prefab == null)
                    throw new InvalidOperationException("Unity could not save the prefab at " + prefabPath + ".");
                return prefab;
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        /// <summary>Makes sure <paramref name="folder"/> (inside Assets) exists and is known to the AssetDatabase.</summary>
        public static void EnsureAssetFolder(string folder)
        {
            folder = (folder ?? "").Replace('\\', '/').TrimEnd('/');
            if (folder.Length == 0 || AssetDatabase.IsValidFolder(folder)) return;

            if (Directory.Exists(folder))
            {
                AssetDatabase.ImportAsset(folder);
                return;
            }

            int slash = folder.LastIndexOf('/');
            if (slash <= 0) return;
            string parent = folder.Substring(0, slash);
            EnsureAssetFolder(parent);
            AssetDatabase.CreateFolder(parent, folder.Substring(slash + 1));
        }

        // ---------------------------------------------------------------- shared helpers

        /// <summary>
        /// Finds a concrete UIViewBase subclass by full name, or (unless <paramref name="fullNameOnly"/>) by short class name.
        /// Returns null when no loaded assembly has it.
        /// </summary>
        public static Type ResolveViewType(string name, bool fullNameOnly = false)
        {
            if (string.IsNullOrEmpty(name)) return null;
            Type byShortName = null;
            foreach (Type type in TypeCache.GetTypesDerivedFrom<UIViewBase>())
            {
                if (type.IsAbstract || type.IsGenericTypeDefinition) continue;
                if (type.FullName == name) return type;
                if (!fullNameOnly && byShortName == null && type.Name == name) byShortName = type;
            }
            return byShortName;
        }

        /// <summary>
        /// Adds every prefab asset whose root has a UIViewBase and that the catalog does not list yet (Undo-able).
        /// Returns how many were added; the others are described in <paramref name="skipped"/>.
        /// </summary>
        public static int AddPrefabsToCatalog(UICatalogSO catalog, IEnumerable<GameObject> prefabs, List<string> skipped = null)
        {
            if (catalog == null || prefabs == null) return 0;
            if (catalog.Entries == null) catalog.Entries = new List<UIViewCatalogEntry>();

            var listed = new HashSet<GameObject>();
            for (int i = 0; i < catalog.Entries.Count; i++)
                if (catalog.Entries[i] != null && catalog.Entries[i].Prefab != null)
                    listed.Add(catalog.Entries[i].Prefab);

            var toAdd = new List<UIViewCatalogEntry>();
            foreach (GameObject prefab in prefabs)
            {
                if (prefab == null) continue;
                if (!EditorUtility.IsPersistent(prefab) || !PrefabUtility.IsPartOfPrefabAsset(prefab) || prefab.transform.parent != null)
                {
                    skipped?.Add(prefab.name + " (not a prefab asset root)");
                    continue;
                }
                var view = prefab.GetComponent<UIViewBase>();
                if (view == null)
                {
                    skipped?.Add(prefab.name + " (no UIViewBase on its root)");
                    continue;
                }
                if (!listed.Add(prefab))
                {
                    skipped?.Add(prefab.name + " (already listed)");
                    continue;
                }
                string typeName = view.GetType().Name;
                toAdd.Add(new UIViewCatalogEntry { ViewTypeName = typeName, AssetKey = typeName, Prefab = prefab });
            }

            if (toAdd.Count == 0) return 0;
            Undo.RecordObject(catalog, "Add UI views");
            catalog.Entries.AddRange(toAdd);
            MarkCatalogChanged(catalog);
            return toAdd.Count;
        }

        /// <summary>Marks the catalog dirty and drops its cached type lookup so a running game sees the edit.</summary>
        public static void MarkCatalogChanged(UICatalogSO catalog)
        {
            if (catalog == null) return;
            EditorUtility.SetDirty(catalog);
            try
            {
                // UICatalogSO only clears its private lookup in OnValidate, which direct list edits do not trigger.
                FieldInfo lookup = typeof(UICatalogSO).GetField("_lookup", BindingFlags.NonPublic | BindingFlags.Instance);
                if (lookup != null) lookup.SetValue(catalog, null);
            }
            catch (Exception)
            {
                // Tooling only; the lookup is rebuilt on the next domain reload anyway.
            }
        }

        /// <summary>
        /// Writes one serialized field of a view (for example "_layer") with Undo, then saves the prefab asset.
        /// Returns false when the field does not exist or the value did not change.
        /// </summary>
        public static bool WriteViewSetting(UIViewBase view, string propertyName, Action<SerializedProperty> write)
        {
            if (view == null || write == null) return false;
            bool changed;
            using (var so = new SerializedObject(view))
            {
                SerializedProperty property = so.FindProperty(propertyName);
                if (property == null) return false;
                write(property);
                changed = so.ApplyModifiedProperties();
            }
            if (changed) SaveViewAsset(view, true);
            return changed;
        }

        /// <summary>Marks the view dirty and, when it lives in a prefab asset and <paramref name="writeToDisk"/> is set, saves that prefab.</summary>
        public static void SaveViewAsset(UIViewBase view, bool writeToDisk)
        {
            if (view == null) return;
            EditorUtility.SetDirty(view);
            if (!writeToDisk) return;

            GameObject root = view.transform.root.gameObject;
            if (!EditorUtility.IsPersistent(root) || !PrefabUtility.IsPartOfPrefabAsset(root)) return;
            try
            {
                PrefabUtility.SavePrefabAsset(root);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[GameCore] Could not save prefab '" + root.name + "': " + ex.Message, root);
            }
        }
    }
}
#endif
