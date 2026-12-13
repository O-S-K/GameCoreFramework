#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace GameCore.Editor.Dashboard
{
    /// <summary>
    /// Unified Studio Editor Dashboard (Menu: GameCore -> Dashboard (Hub) / Ctrl+Alt+G).
    /// Automatically discovers all IGameCoreDashboardTab implementations across all installed
    /// GameCore packages and game assemblies via UnityEditor.TypeCache.
    /// </summary>
    public sealed class GameCoreDashboardWindow : EditorWindow
    {
        private const string SelectedTabSessionKey = "GameCore.Dashboard.SelectedTabId";
        private const float SidebarWidth = 228f;

        private readonly List<IGameCoreDashboardTab> _tabs = new List<IGameCoreDashboardTab>();
        private IGameCoreDashboardTab _activeTab;
        private string _searchQuery = string.Empty;
        private Vector2 _sidebarScroll;
        private Vector2 _contentScroll;
        private float _fillPaneWidth = 600f;
        private IGameCoreDashboardTab _pendingTab;
        private const string PinnedPrefsKey = "GameCore.Hub.Pinned";
        private const string CollapsedPrefsPrefix = "GameCore.Hub.Collapsed.";
        private HashSet<string> _pinned;

        [MenuItem("GameCore/Dashboard (Hub) %&g", false, 0)]
        public static void OpenMenu()
        {
            Open(null);
        }

        public static GameCoreDashboardWindow Open(string tabId = null)
        {
            var win = GetWindow<GameCoreDashboardWindow>("GameCore Hub");
            win.minSize = new Vector2(820f, 540f);
            win.DiscoverTabs();
            if (!string.IsNullOrEmpty(tabId))
                win.SelectTabById(tabId);
            win.Show();
            return win;
        }

        public IReadOnlyList<IGameCoreDashboardTab> Tabs => _tabs;

        public void SelectTabById(string tabId)
        {
            if (string.IsNullOrEmpty(tabId)) return;
            for (int i = 0; i < _tabs.Count; i++)
            {
                if (string.Equals(_tabs[i].Id, tabId, StringComparison.OrdinalIgnoreCase))
                {
                    SetActiveTab(_tabs[i]);
                    return;
                }
            }
        }

        private void OnEnable()
        {
            DiscoverTabs();
        }

        private void OnDisable()
        {
            for (int i = 0; i < _tabs.Count; i++)
            {
                try { _tabs[i].OnDisable(); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
            _tabs.Clear();
            _activeTab = null;
        }

        private void OnInspectorUpdate()
        {
            if (_activeTab != null)
            {
                try { _activeTab.OnInspectorUpdate(); }
                catch { }
            }
            if (Application.isPlaying)
                Repaint();
        }

        private void DiscoverTabs()
        {
            string savedId = _activeTab?.Id ?? SessionState.GetString(SelectedTabSessionKey, "core.overview");

            for (int i = 0; i < _tabs.Count; i++)
            {
                try { _tabs[i].OnDisable(); }
                catch { }
            }
            _tabs.Clear();

            var types = TypeCache.GetTypesDerivedFrom<IGameCoreDashboardTab>();
            foreach (var type in types)
            {
                // Tabs that need constructor arguments (settings pages, ...) come from an IGameCoreDashboardTabProvider instead.
                if (type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition || type.GetConstructor(Type.EmptyTypes) == null)
                    continue;
                try
                {
                    if (Activator.CreateInstance(type) is IGameCoreDashboardTab tab)
                        _tabs.Add(tab);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[GameCore Hub] Failed to instantiate tab '{type.FullName}': {ex.Message}");
                }
            }

            foreach (var providerType in TypeCache.GetTypesDerivedFrom<IGameCoreDashboardTabProvider>())
            {
                if (providerType.IsAbstract || providerType.IsInterface || providerType.GetConstructor(Type.EmptyTypes) == null)
                    continue;
                try
                {
                    var provider = (IGameCoreDashboardTabProvider)Activator.CreateInstance(providerType);
                    foreach (IGameCoreDashboardTab tab in provider.CreateTabs())
                    {
                        if (tab != null && _tabs.All(t => !string.Equals(t.Id, tab.Id, StringComparison.OrdinalIgnoreCase)))
                            _tabs.Add(tab);
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[GameCore Hub] Tab provider '{providerType.FullName}' failed: {ex.Message}");
                }
            }

            _tabs.Sort((a, b) =>
            {
                int cmp = a.Category.CompareTo(b.Category);
                if (cmp != 0) return cmp;
                cmp = a.Order.CompareTo(b.Order);
                if (cmp != 0) return cmp;
                return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            });

            for (int i = 0; i < _tabs.Count; i++)
            {
                try { _tabs[i].OnEnable(); }
                catch (Exception ex) { Debug.LogException(ex); }
            }

            _activeTab = _tabs.FirstOrDefault(t => string.Equals(t.Id, savedId, StringComparison.OrdinalIgnoreCase))
                         ?? _tabs.FirstOrDefault();
        }

        private void SetActiveTab(IGameCoreDashboardTab tab)
        {
            _activeTab = tab;
            if (tab != null)
                SessionState.SetString(SelectedTabSessionKey, tab.Id);
            _contentScroll = Vector2.zero;
            Repaint();
        }

        private void OnGUI()
        {
            if (_pendingTab != null && Event.current.type == EventType.Layout)
            {
                IGameCoreDashboardTab next = _pendingTab;
                _pendingTab = null;
                if (_tabs.Contains(next)) SetActiveTab(next);
            }

            DrawTopToolbar();

            EditorGUILayout.BeginHorizontal();
            DrawSidebar();
            DrawVerticalDivider();
            DrawContentPane();
            EditorGUILayout.EndHorizontal();
        }

        private void DrawTopToolbar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar, GUILayout.Height(24f));

            GUILayout.Label("GameCore Studio Hub", EditorStyles.boldLabel, GUILayout.ExpandWidth(false));
            GUILayout.Space(6f);
            GameCoreDashboardStyles.DrawStatusPill(EditorUserBuildSettings.activeBuildTarget.ToString(), new Color(0.24f, 0.34f, 0.48f));
            GUILayout.Space(4f);
            GameCoreDashboardStyles.DrawStatusPill($"{_tabs.Count} TABS", new Color(0.26f, 0.29f, 0.34f));

            GUILayout.FlexibleSpace();

            DrawQuickSceneSwitcher();
            GUILayout.Space(6f);
            DrawQuickTimeScaleControls();
            GUILayout.Space(6f);

            if (GUILayout.Button("Reload Tabs", EditorStyles.toolbarButton, GUILayout.Width(82f)))
                {
                    DiscoverTabs();
                    GUIUtility.ExitGUI(); // the tab list changed mid-event
                }

            EditorGUILayout.EndHorizontal();
        }

        private static void DrawQuickSceneSwitcher()
        {
            var scenes = EditorBuildSettings.scenes;
            if (scenes == null || scenes.Length == 0) return;

            if (EditorGUILayout.DropdownButton(new GUIContent("Scenes"), FocusType.Passive, EditorStyles.toolbarDropDown, GUILayout.Width(68f)))
            {
                var menu = new GenericMenu();
                for (int i = 0; i < scenes.Length; i++)
                {
                    string path = scenes[i].path;
                    if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                    string label = $"{i}: {Path.GetFileNameWithoutExtension(path)}";
                    bool isCurrent = string.Equals(EditorSceneManager.GetActiveScene().path, path, StringComparison.OrdinalIgnoreCase);
                    menu.AddItem(new GUIContent(label), isCurrent, () =>
                    {
                        if (Application.isPlaying)
                        {
                            UnityEngine.SceneManagement.SceneManager.LoadScene(Path.GetFileNameWithoutExtension(path));
                        }
                        else if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                        {
                            EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                        }
                    });
                }
                menu.ShowAsContext();
            }
        }

        private static void DrawQuickTimeScaleControls()
        {
            using (new EditorGUI.DisabledScope(!Application.isPlaying))
            {
                GUILayout.Label($"Time: {Time.timeScale:0.##}x", EditorStyles.miniLabel, GUILayout.Width(62f));
                DrawTimeScaleButton("0.25x", 0.25f);
                DrawTimeScaleButton("0.5x", 0.5f);
                DrawTimeScaleButton("1x", 1f);
                DrawTimeScaleButton("2x", 2f);
            }
        }

        private static void DrawTimeScaleButton(string label, float scale)
        {
            bool active = Application.isPlaying && Mathf.Approximately(Time.timeScale, scale);
            var prevBg = GUI.backgroundColor;
            if (active) GUI.backgroundColor = new Color(0.35f, 0.72f, 1f);
            if (GUILayout.Button(label, EditorStyles.toolbarButton, GUILayout.Width(38f)))
                Time.timeScale = scale;
            GUI.backgroundColor = prevBg;
        }

        private void DrawSidebar()
        {
            EditorGUILayout.BeginVertical(GUILayout.Width(SidebarWidth), GUILayout.ExpandHeight(true));

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            _searchQuery = EditorGUILayout.TextField(_searchQuery, EditorStyles.toolbarSearchField);
            if (!string.IsNullOrEmpty(_searchQuery) && GUILayout.Button("×", EditorStyles.toolbarButton, GUILayout.Width(20f)))
            {
                _searchQuery = string.Empty;
                GUI.FocusControl(null);
            }
            EditorGUILayout.EndHorizontal();

            _sidebarScroll = EditorGUILayout.BeginScrollView(_sidebarScroll);

            string filter = _searchQuery?.Trim() ?? string.Empty;
            bool searching = filter.Length > 0;
            EnsurePinnedLoaded();

            // PINNED first, then one collapsible group per category with its tab count.
            var pinned = new List<IGameCoreDashboardTab>();
            for (int i = 0; i < _tabs.Count; i++)
                if (_pinned.Contains(_tabs[i].Id) && MatchesFilter(_tabs[i], filter)) pinned.Add(_tabs[i]);
            if (pinned.Count > 0)
            {
                bool open = DrawGroupHeader("pinned", "PINNED", pinned.Count, searching);
                if (open || searching)
                    for (int i = 0; i < pinned.Count; i++) DrawSidebarRow(pinned[i], true);
            }

            int index = 0;
            while (index < _tabs.Count)
            {
                GameCoreDashboardCategory category = _tabs[index].Category;
                int end = index;
                var members = new List<IGameCoreDashboardTab>();
                while (end < _tabs.Count && _tabs[end].Category == category)
                {
                    if (MatchesFilter(_tabs[end], filter)) members.Add(_tabs[end]);
                    end++;
                }
                index = end;
                if (members.Count == 0) continue;

                bool open = DrawGroupHeader(category.ToString(), category.ToString().ToUpperInvariant(), members.Count, searching);
                if (!open && !searching) continue;
                for (int i = 0; i < members.Count; i++) DrawSidebarRow(members[i], false);
            }

            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
        }

        private static bool MatchesFilter(IGameCoreDashboardTab tab, string filter)
        {
            return string.IsNullOrEmpty(filter) ||
                   tab.Title.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   tab.Category.ToString().IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Group header with a fold arrow and a count. Returns whether the group is open.</summary>
        private bool DrawGroupHeader(string key, string label, int count, bool searching)
        {
            string prefsKey = CollapsedPrefsPrefix + key;
            bool open = !EditorPrefs.GetBool(prefsKey, false);
            Rect rect = GUILayoutUtility.GetRect(SidebarWidth - 16f, 26f, GUILayout.ExpandWidth(true));

            if (Event.current.type == EventType.Repaint)
            {
                if (rect.Contains(Event.current.mousePosition)) EditorGUI.DrawRect(rect, new Color(1f, 1f, 1f, 0.03f));
                EditorStyles.foldout.Draw(new Rect(rect.x + 6f, rect.y + 9f, 13f, 13f), false, false, open || searching, false);
            }

            var labelRect = new Rect(rect.x + 12f, rect.y, rect.width - 50f, rect.height);
            GUI.Label(labelRect, label, GameCoreDashboardStyles.CategoryHeader);
            var countRect = new Rect(rect.xMax - 40f, rect.y, 32f, rect.height);
            GUIStyle countStyle = GameCoreDashboardStyles.CategoryHeader;
            TextAnchor previous = countStyle.alignment;
            countStyle.alignment = TextAnchor.LowerRight;
            Color previousColor = GUI.contentColor;
            GUI.contentColor = new Color(1f, 1f, 1f, 0.6f);
            GUI.Label(countRect, count.ToString(), countStyle);
            GUI.contentColor = previousColor;
            countStyle.alignment = previous;

            if (!searching && Event.current.type == EventType.MouseDown && Event.current.button == 0 && rect.Contains(Event.current.mousePosition))
            {
                if (open) EditorPrefs.SetBool(prefsKey, true);
                else EditorPrefs.DeleteKey(prefsKey);
                Event.current.Use();
                Repaint();
            }
            return open;
        }

        private void DrawSidebarRow(IGameCoreDashboardTab tab, bool inPinnedGroup)
        {
            bool selected = ReferenceEquals(_activeTab, tab);
            Rect rowRect = GUILayoutUtility.GetRect(SidebarWidth - 16f, 26f, GUILayout.ExpandWidth(true));
            if (selected)
            {
                EditorGUI.DrawRect(rowRect, EditorGUIUtility.isProSkin
                    ? new Color(0.18f, 0.39f, 0.68f, 0.92f)
                    : new Color(0.22f, 0.45f, 0.78f, 0.92f));
            }
            else if (rowRect.Contains(Event.current.mousePosition))
            {
                EditorGUI.DrawRect(rowRect, new Color(1f, 1f, 1f, 0.06f));
            }

            if (Event.current.type == EventType.ContextClick && rowRect.Contains(Event.current.mousePosition))
            {
                var menu = new GenericMenu();
                bool isPinned = _pinned.Contains(tab.Id);
                menu.AddItem(new GUIContent(isPinned ? "Unpin" : "Pin to top"), false, () => TogglePinned(tab));
                menu.ShowAsContext();
                Event.current.Use();
            }

            // Switch on the next Layout pass: changing the tab mid-event would make Layout and Repaint draw
            // different controls ("Getting control N's position in a group with only N controls").
            if (GUI.Button(rowRect, GUIContent.none, GUIStyle.none))
            {
                _pendingTab = tab;
                Repaint();
            }

            string badge = null;
            try { badge = tab.BadgeText; } catch { }

            float badgeWidth = 0f;
            if (!string.IsNullOrEmpty(badge))
            {
                var badgeContent = new GUIContent(badge);
                badgeWidth = GameCoreDashboardStyles.BadgeStyle.CalcSize(badgeContent).x + 8f;
                var badgeRect = new Rect(rowRect.xMax - badgeWidth - 6f, rowRect.y + 5f, badgeWidth, 16f);
                EditorGUI.DrawRect(badgeRect, GameCoreDashboardStyles.GetBadgeColor(badge));
                var prev = GUI.contentColor;
                GUI.contentColor = Color.white;
                GUI.Label(badgeRect, badgeContent, GameCoreDashboardStyles.BadgeStyle);
                GUI.contentColor = prev;
            }

            string title = inPinnedGroup ? tab.Title + "  ·  " + tab.Category : tab.Title;
            var labelRect = new Rect(rowRect.x + 12f, rowRect.y, rowRect.width - badgeWidth - 20f, rowRect.height);
            GUI.Label(labelRect, title, selected ? GameCoreDashboardStyles.SidebarItemSelected : GameCoreDashboardStyles.SidebarItem);
        }

        private void EnsurePinnedLoaded()
        {
            if (_pinned != null) return;
            _pinned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in EditorPrefs.GetString(PinnedPrefsKey, "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                _pinned.Add(id);
        }

        private void TogglePinned(IGameCoreDashboardTab tab)
        {
            EnsurePinnedLoaded();
            if (!_pinned.Remove(tab.Id)) _pinned.Add(tab.Id);
            EditorPrefs.SetString(PinnedPrefsKey, string.Join("\n", _pinned));
            Repaint();
        }

        private static void DrawVerticalDivider()
        {
            Rect r = GUILayoutUtility.GetRect(1f, 1f, GUILayout.Width(1f), GUILayout.ExpandHeight(true));
            EditorGUI.DrawRect(r, EditorGUIUtility.isProSkin ? new Color(0.12f, 0.12f, 0.12f) : new Color(0.65f, 0.65f, 0.65f));
        }

        private void DrawContentPane()
        {
            EditorGUILayout.BeginVertical(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));

            if (_activeTab == null)
            {
                EditorGUILayout.HelpBox("No Dashboard tabs discovered.", MessageType.Info);
                EditorGUILayout.EndVertical();
                return;
            }

            // Tab Banner
            EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
            EditorGUILayout.BeginVertical();
            EditorGUILayout.LabelField(_activeTab.Title, GameCoreDashboardStyles.SectionHeader);
            EditorGUILayout.LabelField($"Category: {_activeTab.Category}  •  Tab ID: {_activeTab.Id}", GameCoreDashboardStyles.MutedLabel);
            EditorGUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            EnsurePinnedLoaded();
            GUILayout.BeginVertical();
            GUILayout.Space(6f);
            if (GUILayout.Button(_pinned.Contains(_activeTab.Id) ? "Unpin" : "Pin to top", EditorStyles.miniButton, GUILayout.Width(74f)))
                TogglePinned(_activeTab);
            GUILayout.EndVertical();
            string badge = null;
            try { badge = _activeTab.BadgeText; } catch { }
            if (!string.IsNullOrEmpty(badge))
            {
                GUILayout.BeginVertical();
                GUILayout.Space(8f);
                GameCoreDashboardStyles.DrawStatusPill(badge, GameCoreDashboardStyles.GetBadgeColor(badge));
                GUILayout.EndVertical();
            }
            EditorGUILayout.EndHorizontal();

            if (_activeTab is IGameCoreFillTab)
            {
                // The tab owns the whole pane (toolbar, split view, status bar); no outer scroll view, so its lists get a real height.
                // Measure the real pane width (the sidebar, divider and margins vary with the skin), then leave room for a
                // vertical scrollbar inside the tab so tables never spill past the pane.
                Rect probe = GUILayoutUtility.GetRect(0f, 0f, GUILayout.ExpandWidth(true));
                if (Event.current.type == EventType.Repaint && probe.width > 1f) _fillPaneWidth = probe.width;
                GameCoreEditorUI.PaneWidth = Mathf.Max(200f, _fillPaneWidth - 14f);
                GameCoreEditorUI.RepaintHost = Repaint;
                GUILayout.BeginVertical(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                try
                {
                    _activeTab.OnGUI();
                }
                catch (Exception ex) when (!(ex is ExitGUIException))
                {
                    Debug.LogException(ex);
                }
                GUILayout.EndVertical();
            }
            else
            {
                _contentScroll = EditorGUILayout.BeginScrollView(_contentScroll, GUILayout.ExpandHeight(true));
                GUILayout.BeginVertical(new GUIStyle { padding = new RectOffset(8, 12, 4, 12) });
                try
                {
                    _activeTab.OnGUI();
                }
                catch (Exception ex)
                {
                    EditorGUILayout.HelpBox($"Tab '{_activeTab.Title}' threw an exception:\n{ex.Message}", MessageType.Error);
                }
                GUILayout.EndVertical();
                EditorGUILayout.EndScrollView();
            }

            EditorGUILayout.EndVertical();
        }
    }
}
#endif
