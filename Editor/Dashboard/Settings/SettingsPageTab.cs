#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace GameCore.Editor.Dashboard.Settings
{
    /// <summary>
    /// A Hub page built from <see cref="GameCoreSettingsAttribute"/>: one card per settings asset, each with its
    /// inspector embedded, plus a "Create" card for every type that has no asset yet.
    /// </summary>
    public sealed class SettingsPageTab : IGameCoreDashboardTab, IGameCoreFillTab
    {
        private const string CollapsedKeyPrefix = "GameCore.Settings.Collapsed.";
        private const float HeaderHeight = 44f;

        private sealed class Card
        {
            public SettingsTypeInfo Info;
            public Object Asset;      // null when the type has no asset yet
            public string AssetPath;
            public string Title;
            public string SearchText; // title, type, path and property names, lower-case
            public UnityEditor.Editor Editor;
            public bool Collapsed;
            public string CollapsedKey;
        }

        private readonly SettingsPageInfo _page;
        private readonly List<Card> _cards = new List<Card>();
        private Vector2 _scroll;
        private string _search = "";
        private bool _dirty = true;
        private string _status = "";
        private MessageType _statusType = MessageType.None;
        private static GUIStyle s_Card;

        public SettingsPageTab(SettingsPageInfo page)
        {
            _page = page ?? throw new ArgumentNullException(nameof(page));
        }

        public SettingsPageInfo Page => _page;
        public string Id => _page.Id;
        public string Title => _page.Title;
        public GameCoreDashboardCategory Category => _page.Category;
        public int Order => 100 + _page.Order;

        public string BadgeText
        {
            get
            {
                int missing = 0;
                for (int i = 0; i < _cards.Count; i++)
                    if (_cards[i].Asset == null) missing++;
                return missing > 0 ? "WARN " + missing : "";
            }
        }

        private static GUIStyle CardStyle => s_Card ??= new GUIStyle("HelpBox")
        {
            padding = new RectOffset(0, 0, 0, 6),
            margin = new RectOffset(0, 0, 0, 0)
        };

        public void OnEnable()
        {
            EditorApplication.projectChanged += MarkDirty;
            Undo.undoRedoPerformed += GameCoreEditorUI.Repaint;
            Rescan();
        }

        public void OnDisable()
        {
            EditorApplication.projectChanged -= MarkDirty;
            Undo.undoRedoPerformed -= GameCoreEditorUI.Repaint;
            DestroyEditors();
            _cards.Clear();
        }

        public void OnInspectorUpdate() { }

        private void MarkDirty()
        {
            _dirty = true;
            GameCoreEditorUI.Repaint();
        }

        // ================================================================ GUI

        public void OnGUI()
        {
            if (_dirty && Event.current.type == EventType.Layout) Rescan();

            GameCoreEditorUI.BeginToolbar();
            _search = GameCoreEditorUI.SearchField(_search, 160f);
            GUILayout.FlexibleSpace();
            if (GameCoreEditorUI.ToolbarButton("Expand all")) SetAllCollapsed(false);
            if (GameCoreEditorUI.ToolbarButton("Collapse all")) SetAllCollapsed(true);
            if (GameCoreEditorUI.ToolbarButton("Refresh", 0f, "Find the assets again.")) _dirty = true;
            GameCoreEditorUI.EndToolbar();

            string search = (_search ?? "").Trim().ToLowerInvariant();
            int shown = 0, missing = 0;

            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
            GUILayout.BeginVertical(new GUIStyle { padding = new RectOffset(12, 12, 10, 12) });
            for (int i = 0; i < _cards.Count; i++)
            {
                Card card = _cards[i];
                if (card.Asset == null) missing++;
                if (search.Length > 0 && card.SearchText.IndexOf(search, StringComparison.Ordinal) < 0) continue;
                shown++;
                DrawCard(card);
                GUILayout.Space(10f);
            }

            if (shown == 0)
                GameCoreEditorUI.EmptyStateFill(_cards.Count == 0
                    ? "No settings type is registered on this page."
                    : "No card matches \"" + _search + "\". The search looks at card titles, type names, asset paths and field names.");
            GUILayout.EndVertical();
            EditorGUILayout.EndScrollView();

            string right = _cards.Count - missing + " asset(s)" + (missing > 0 ? " · " + missing + " missing" : "") +
                           (search.Length > 0 ? " · " + shown + " shown" : "");
            GameCoreEditorUI.StatusBar(_status, right, _statusType);
        }

        private void DrawCard(Card card)
        {
            EditorGUILayout.BeginVertical(CardStyle);

            Rect header = GUILayoutUtility.GetRect(10f, HeaderHeight, GUILayout.ExpandWidth(true));
            DrawHeader(card, header);

            if (card.Asset == null)
            {
                DrawMissing(card);
            }
            else if (!card.Collapsed)
            {
                Rect line = GUILayoutUtility.GetRect(10f, 1f, GUILayout.ExpandWidth(true));
                if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(line, GameCoreEditorUI.Line);
                GUILayout.Space(6f);
                DrawInspector(card);
            }

            EditorGUILayout.EndVertical();
        }

        private void DrawHeader(Card card, Rect rect)
        {
            Rect inner = GameCoreEditorUI.Inset(rect, 10f, 5f);

            // Buttons first so they get the click before the header's toggle.
            if (card.Asset != null)
            {
                Rect menu = GameCoreEditorUI.TakeRight(ref inner, 24f);
                if (GUI.Button(new Rect(menu.x, menu.y + 7f, menu.width, 20f), GameCoreEditorUI.Icon("_Menu", "More"), EditorStyles.iconButton))
                    ShowCardMenu(card);
                inner.width -= 4f;
                Rect select = GameCoreEditorUI.TakeRight(ref inner, 56f);
                if (GUI.Button(new Rect(select.x, select.y + 7f, select.width, 20f), new GUIContent("Select", "Select the asset (shows it in the Inspector)."), EditorStyles.miniButton))
                {
                    Selection.activeObject = card.Asset;
                    EditorGUIUtility.PingObject(card.Asset);
                }
                inner.width -= 4f;
                Rect ping = GameCoreEditorUI.TakeRight(ref inner, 48f);
                if (GUI.Button(new Rect(ping.x, ping.y + 7f, ping.width, 20f), new GUIContent("Ping", "Highlight the asset in the Project window."), EditorStyles.miniButton))
                    EditorGUIUtility.PingObject(card.Asset);
                inner.width -= 8f;
            }

            Rect arrow = GameCoreEditorUI.TakeLeft(ref inner, card.Asset != null ? 16f : 0f);
            if (card.Asset != null && Event.current.type == EventType.Repaint)
                EditorStyles.foldout.Draw(new Rect(arrow.x, arrow.y + 10f, 14f, 14f), false, false, !card.Collapsed, false);

            var titleRect = new Rect(inner.x, inner.y + 1f, inner.width, 18f);
            var subRect = new Rect(inner.x, inner.y + 18f, inner.width, 16f);
            GUI.Label(titleRect, card.Title, GameCoreEditorUI.Title);
            string sub = card.Asset != null ? card.AssetPath : card.Info.Type.FullName + " — no asset yet";
            if (!string.IsNullOrEmpty(card.Info.Attribute.Description)) sub = card.Info.Attribute.Description + "   ·   " + sub;
            GUI.Label(subRect, new GUIContent(sub, card.Info.Type.FullName + (card.AssetPath != null ? "\n" + card.AssetPath : "")), GameCoreEditorUI.RowLabelMuted);

            Event e = Event.current;
            if (card.Asset != null && e.type == EventType.MouseDown && e.button == 0 && rect.Contains(e.mousePosition))
            {
                if (e.clickCount == 2)
                {
                    Selection.activeObject = card.Asset;
                }
                else
                {
                    card.Collapsed = !card.Collapsed;
                    SaveCollapsed(card);
                }
                GUI.FocusControl(null);
                e.Use();
            }
            else if (card.Asset != null && e.type == EventType.ContextClick && rect.Contains(e.mousePosition))
            {
                ShowCardMenu(card);
                e.Use();
            }
        }

        private void DrawInspector(Card card)
        {
            if (card.Editor == null || card.Editor.target != card.Asset)
                UnityEditor.Editor.CreateCachedEditor(card.Asset, null, ref card.Editor);
            if (card.Editor == null) return;

            float previousLabelWidth = EditorGUIUtility.labelWidth;
            bool previousWide = EditorGUIUtility.wideMode;
            EditorGUIUtility.labelWidth = Mathf.Clamp((GameCoreEditorUI.PaneWidth - 60f) * 0.4f, 120f, 320f);
            EditorGUIUtility.wideMode = GameCoreEditorUI.PaneWidth > 420f;

            GUILayout.BeginHorizontal();
            GUILayout.Space(14f);
            GUILayout.BeginVertical();
            try
            {
                card.Editor.OnInspectorGUI();
            }
            catch (ExitGUIException)
            {
                throw;
            }
            catch (Exception ex)
            {
                EditorGUILayout.HelpBox("The inspector of " + card.Info.Type.Name + " threw: " + ex.Message, MessageType.Error);
            }
            GUILayout.EndVertical();
            GUILayout.Space(10f);
            GUILayout.EndHorizontal();

            EditorGUIUtility.labelWidth = previousLabelWidth;
            EditorGUIUtility.wideMode = previousWide;
        }

        private void DrawMissing(Card card)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Space(10f);
            string target = DefaultAssetPath(card.Info);
            GUILayout.Label(new GUIContent("Nothing to edit yet. Create the asset to start, then fill in its values here.", target),
                GameCoreEditorUI.WrapMini, GUILayout.ExpandWidth(true));
            string createTip = string.IsNullOrEmpty(card.Info.Attribute.DefaultAssetPath)
                ? "Choose where to save the new asset."
                : "Create it at " + target + ".";
            if (GUILayout.Button(new GUIContent("Create", createTip), GUILayout.Width(70f)))
                EditorApplication.delayCall += () => CreateAsset(card.Info, askForPath: string.IsNullOrEmpty(card.Info.Attribute.DefaultAssetPath));
            if (GUILayout.Button(new GUIContent("Create at…", "Choose where to save the new asset."), GUILayout.Width(84f)))
                EditorApplication.delayCall += () => CreateAsset(card.Info, askForPath: true);
            GUILayout.Space(10f);
            GUILayout.EndHorizontal();
        }

        private void ShowCardMenu(Card card)
        {
            var menu = new GenericMenu();
            Object asset = card.Asset;
            string path = card.AssetPath;
            menu.AddItem(new GUIContent("Ping"), false, () => EditorGUIUtility.PingObject(asset));
            menu.AddItem(new GUIContent("Select"), false, () => Selection.activeObject = asset);
            menu.AddItem(new GUIContent("Open in its own window"), false, () => EditorUtility.OpenPropertyEditor(asset));
            menu.AddItem(new GUIContent("Show in Explorer"), false, () => EditorUtility.RevealInFinder(path));
            menu.AddItem(new GUIContent("Copy path"), false, () => EditorGUIUtility.systemCopyBuffer = path);
            menu.AddItem(new GUIContent("Copy type name"), false, () => EditorGUIUtility.systemCopyBuffer = card.Info.Type.FullName);
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Create another " + card.Info.Title + "…"), false, () => CreateAsset(card.Info, askForPath: true));
            menu.ShowAsContext();
        }

        // ================================================================ data

        private void Rescan()
        {
            _dirty = false;
            DestroyEditors();
            _cards.Clear();

            foreach (SettingsTypeInfo info in _page.Types)
            {
                List<Object> assets = FindAssets(info.Type);
                if (assets.Count == 0)
                {
                    _cards.Add(MakeCard(info, null, assets.Count));
                    continue;
                }
                foreach (Object asset in assets)
                    _cards.Add(MakeCard(info, asset, assets.Count));
            }
            GameCoreEditorUI.Repaint();
        }

        private static Card MakeCard(SettingsTypeInfo info, Object asset, int assetsOfType)
        {
            var card = new Card { Info = info, Asset = asset };
            card.AssetPath = asset != null ? AssetDatabase.GetAssetPath(asset) : null;
            card.Title = asset != null && assetsOfType > 1 ? info.Title + " — " + asset.name : info.Title;
            card.CollapsedKey = CollapsedKeyPrefix + (asset != null ? AssetDatabase.AssetPathToGUID(card.AssetPath) : info.Type.FullName);
            card.Collapsed = EditorPrefs.GetBool(card.CollapsedKey, false);
            card.SearchText = BuildSearchText(card);
            return card;
        }

        /// <summary>Every asset whose type is exactly <paramref name="type"/>, sorted by path.</summary>
        public static List<Object> FindAssets(Type type)
        {
            var result = new List<Object>();
            foreach (string guid in AssetDatabase.FindAssets("t:" + type.Name))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
                {
                    if (asset != null && asset.GetType() == type && !result.Contains(asset))
                        result.Add(asset);
                }
            }
            result.Sort((a, b) => string.Compare(AssetDatabase.GetAssetPath(a), AssetDatabase.GetAssetPath(b), StringComparison.OrdinalIgnoreCase));
            return result;
        }

        private static string BuildSearchText(Card card)
        {
            var parts = new List<string> { card.Title, card.Info.Type.FullName, card.AssetPath ?? "", card.Info.Attribute.Description ?? "" };
            if (card.Asset != null)
            {
                using (var so = new SerializedObject(card.Asset))
                {
                    SerializedProperty it = so.GetIterator();
                    int guard = 0;
                    bool enter = true;
                    while (it.NextVisible(enter) && guard++ < 400)
                    {
                        enter = it.propertyType == SerializedPropertyType.Generic && !it.isArray;
                        parts.Add(it.displayName);
                        if (it.propertyType == SerializedPropertyType.String) parts.Add(it.stringValue);
                    }
                }
            }
            return string.Join("\n", parts).ToLowerInvariant();
        }

        private void SetAllCollapsed(bool collapsed)
        {
            foreach (Card card in _cards)
            {
                if (card.Asset == null) continue;
                card.Collapsed = collapsed;
                SaveCollapsed(card);
            }
        }

        private static void SaveCollapsed(Card card)
        {
            if (card.Collapsed) EditorPrefs.SetBool(card.CollapsedKey, true);
            else EditorPrefs.DeleteKey(card.CollapsedKey);
        }

        private void DestroyEditors()
        {
            foreach (Card card in _cards)
            {
                if (card.Editor != null) Object.DestroyImmediate(card.Editor);
                card.Editor = null;
            }
        }

        /// <summary>The attribute's DefaultAssetPath, else "Assets/_Game/Data/&lt;Type&gt;.asset".</summary>
        public static string DefaultAssetPath(SettingsTypeInfo info)
        {
            string path = info.Attribute.DefaultAssetPath;
            if (string.IsNullOrWhiteSpace(path)) path = "Assets/_Game/Data/" + info.Type.Name + ".asset";
            path = path.Replace('\\', '/').Trim();
            if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)) path = path.TrimEnd('/') + "/" + info.Type.Name + ".asset";
            return path;
        }

        private void CreateAsset(SettingsTypeInfo info, bool askForPath)
        {
            string path = DefaultAssetPath(info);
            if (askForPath)
            {
                string folder = Path.GetDirectoryName(path)?.Replace('\\', '/');
                while (!string.IsNullOrEmpty(folder) && !AssetDatabase.IsValidFolder(folder))
                    folder = Path.GetDirectoryName(folder)?.Replace('\\', '/');
                path = EditorUtility.SaveFilePanelInProject("Create " + info.Title, Path.GetFileName(path), "asset",
                    "Where should the new " + info.Title + " be saved?", string.IsNullOrEmpty(folder) ? "Assets" : folder);
                if (string.IsNullOrEmpty(path)) return;
            }
            else if (!path.StartsWith("Assets/", StringComparison.Ordinal))
            {
                SetStatus("DefaultAssetPath of " + info.Type.Name + " must start with Assets/: " + path, MessageType.Error);
                return;
            }

            if (File.Exists(path))
            {
                SetStatus(path + " already exists; nothing was created.", MessageType.Warning);
                EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(path));
                return;
            }

            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
                AssetDatabase.Refresh();
            }

            ScriptableObject asset = ScriptableObject.CreateInstance(info.Type);
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            EditorGUIUtility.PingObject(asset);
            SetStatus("Created " + path + ".", MessageType.Info);
            MarkDirty();
        }

        private void SetStatus(string message, MessageType type)
        {
            _status = message;
            _statusType = type;
            GameCoreEditorUI.Repaint();
        }
    }
}
#endif
