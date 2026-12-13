#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.Pooling;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// Pool monitor: live active / inactive / peak counts per pool while playing (so prewarm sizes can be tuned),
    /// plus a PoolCatalogSO checker and a one-click "add selected prefabs" in Edit Mode.
    /// </summary>
    public sealed class PoolDashboardTab : IGameCoreDashboardTab
    {
        private readonly List<string> _problems = new List<string>();
        private PoolCatalogSO _catalog;
        private Vector2 _liveScroll;
        private Vector2 _catalogScroll;
        private bool _sortByActive = true;

        public string Id => "core.pool";
        public string Title => "Pools";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 31;
        public string BadgeText => _problems.Count > 0 ? "WARN " + _problems.Count : "";

        public void OnEnable()
        {
            if (_catalog == null)
            {
                string[] guids = AssetDatabase.FindAssets("t:PoolCatalogSO");
                if (guids.Length > 0)
                    _catalog = AssetDatabase.LoadAssetAtPath<PoolCatalogSO>(AssetDatabase.GUIDToAssetPath(guids[0]));
            }
            Validate();
        }

        public void OnDisable() { }
        public void OnInspectorUpdate() { }

        public void OnGUI()
        {
            DrawLiveCard();
            DrawCatalogCard();
        }

        // ---------------------------------------------------------------- live

        private void DrawLiveCard()
        {
            GameCoreDashboardStyles.BeginCard("Live pools",
                "Peak = most instances in use at once this session. A peak above the prewarm count means the pool had to grow during gameplay.");

            if (!Application.isPlaying || GameCoreContext.RootContainer == null ||
                !GameCoreContext.RootContainer.TryResolve<IPrefabPoolService>(out var service) ||
                !(service is PrefabPoolService pool))
            {
                EditorGUILayout.LabelField("Enter Play Mode with the Pooling module installed to see live pools.", GameCoreDashboardStyles.MutedLabel);
                GameCoreDashboardStyles.EndCard();
                return;
            }

            IReadOnlyList<PoolEntryStats> stats = pool.GetAllStats();
            var rows = new List<PoolEntryStats>(stats);
            if (_sortByActive) rows.Sort((a, b) => b.ActiveCount.CompareTo(a.ActiveCount));
            else rows.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(rows.Count + " pools, " + pool.ActiveInstanceCount + " active instances", EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            _sortByActive = GUILayout.Toggle(_sortByActive, "Sort by active", EditorStyles.miniButton, GUILayout.Width(100f));
            if (GUILayout.Button("Despawn all", EditorStyles.miniButton, GUILayout.Width(90f)))
                pool.DespawnAll();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Pool", EditorStyles.miniBoldLabel, GUILayout.MinWidth(150f));
            EditorGUILayout.LabelField("Group", EditorStyles.miniBoldLabel, GUILayout.Width(80f));
            EditorGUILayout.LabelField("Active / Total", EditorStyles.miniBoldLabel, GUILayout.Width(190f));
            EditorGUILayout.LabelField("Peak", EditorStyles.miniBoldLabel, GUILayout.Width(44f));
            GUILayout.Space(70f);
            EditorGUILayout.EndHorizontal();

            _liveScroll = EditorGUILayout.BeginScrollView(_liveScroll, GUILayout.MaxHeight(300f));
            for (int i = 0; i < rows.Count; i++)
            {
                PoolEntryStats row = rows[i];
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(row.Name, GUILayout.MinWidth(150f));
                EditorGUILayout.LabelField(row.Group, GameCoreDashboardStyles.MutedLabel, GUILayout.Width(80f));
                Rect bar = GUILayoutUtility.GetRect(190f, 16f, GUILayout.Width(190f));
                float fill = row.TotalCount > 0 ? (float)row.ActiveCount / row.TotalCount : 0f;
                EditorGUI.ProgressBar(bar, fill, row.ActiveCount + " / " + row.TotalCount);
                EditorGUILayout.LabelField(row.PeakActiveCount.ToString(), GUILayout.Width(44f));
                if (GUILayout.Button("Despawn", EditorStyles.miniButton, GUILayout.Width(66f)))
                    pool.DespawnGroup(row.Group);
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.LabelField("\"Despawn\" returns every instance of that row's group to its pool.", GameCoreDashboardStyles.MutedLabel);

            GameCoreDashboardStyles.EndCard();
        }

        // ---------------------------------------------------------------- catalog

        private void DrawCatalogCard()
        {
            GameCoreDashboardStyles.BeginCard("Pool catalog", "Prefabs listed here are prewarmed at boot and can be spawned by key: Core.Pool.Spawn(\"Key\", position).");

            EditorGUILayout.BeginHorizontal();
            var picked = (PoolCatalogSO)EditorGUILayout.ObjectField(_catalog, typeof(PoolCatalogSO), false);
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
                EditorGUILayout.HelpBox("Pick or create a PoolCatalogSO, then assign it to GameCoreRoot > Pool Catalog.", MessageType.Info);
                GameCoreDashboardStyles.EndCard();
                return;
            }

            for (int i = 0; i < _problems.Count; i++)
                EditorGUILayout.HelpBox(_problems[i], MessageType.Warning);

            int totalPrewarm = 0;
            _catalogScroll = EditorGUILayout.BeginScrollView(_catalogScroll, GUILayout.MaxHeight(260f));
            for (int i = 0; i < _catalog.Entries.Count; i++)
            {
                PoolCatalogEntry entry = _catalog.Entries[i];
                if (entry == null) continue;
                totalPrewarm += Mathf.Max(0, entry.PrewarmCount);

                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(string.IsNullOrEmpty(entry.AssetKey) ? "(no key)" : entry.AssetKey, GUILayout.MinWidth(140f));
                EditorGUILayout.LabelField(entry.Group, GameCoreDashboardStyles.MutedLabel, GUILayout.Width(80f));

                EditorGUI.BeginChangeCheck();
                EditorGUILayout.LabelField("Prewarm", GUILayout.Width(54f));
                int prewarm = EditorGUILayout.IntField(entry.PrewarmCount, GUILayout.Width(44f));
                EditorGUILayout.LabelField("Max", GUILayout.Width(28f));
                int max = EditorGUILayout.IntField(entry.MaxSize, GUILayout.Width(44f));
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_catalog, "Change pool sizes");
                    entry.PrewarmCount = Mathf.Max(0, prewarm);
                    entry.MaxSize = Mathf.Max(0, max);
                    EditorUtility.SetDirty(_catalog);
                    Validate();
                }

                EditorGUILayout.LabelField(entry.LimitMode.ToString(), GameCoreDashboardStyles.MutedLabel, GUILayout.Width(70f));
                using (new EditorGUI.DisabledScope(entry.Prefab == null))
                {
                    if (GUILayout.Button("Ping", EditorStyles.miniButton, GUILayout.Width(40f)))
                        EditorGUIUtility.PingObject(entry.Prefab);
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();

            EditorGUILayout.LabelField(_catalog.Entries.Count + " pools, " + totalPrewarm + " instances created at boot (Max 0 = unlimited).",
                GameCoreDashboardStyles.MutedLabel);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Add selected prefabs"))
                AddSelectedPrefabs();
            if (GUILayout.Button("Edit all fields in the Inspector"))
                Selection.activeObject = _catalog;
            EditorGUILayout.EndHorizontal();

            GameCoreDashboardStyles.EndCard();
        }

        /// <summary>Problems that break spawning by key: missing prefab, missing or duplicate key, a max size below the prewarm count.</summary>
        public static List<string> FindProblems(PoolCatalogSO catalog)
        {
            var problems = new List<string>();
            if (catalog == null || catalog.Entries == null) return problems;

            var seen = new HashSet<string>();
            for (int i = 0; i < catalog.Entries.Count; i++)
            {
                PoolCatalogEntry entry = catalog.Entries[i];
                if (entry == null) continue;
                string label = string.IsNullOrEmpty(entry.AssetKey) ? "Entry #" + (i + 1) : "'" + entry.AssetKey + "'";

                if (entry.Prefab == null && string.IsNullOrEmpty(entry.AssetKey))
                    problems.Add(label + " has neither a prefab nor an asset key.");
                else if (string.IsNullOrEmpty(entry.AssetKey))
                    problems.Add(label + " has no key, so it cannot be spawned by name.");
                else if (!seen.Add(entry.AssetKey))
                    problems.Add("Duplicate key " + label + ": the entries share one pool.");

                if (entry.MaxSize > 0 && entry.PrewarmCount > entry.MaxSize)
                    problems.Add(label + " prewarms " + entry.PrewarmCount + " but its max size is " + entry.MaxSize + ".");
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
            string path = EditorUtility.SaveFilePanelInProject("Create Pool Catalog", "PoolCatalogSO", "asset", "Where should the pool catalog be saved?");
            if (string.IsNullOrEmpty(path)) return;
            var asset = ScriptableObject.CreateInstance<PoolCatalogSO>();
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
            Undo.RecordObject(_catalog, "Add pool prefabs");
            foreach (UnityEngine.Object obj in Selection.GetFiltered(typeof(GameObject), SelectionMode.Assets))
            {
                var prefab = (GameObject)obj;
                if (!PrefabUtility.IsPartOfPrefabAsset(prefab) || existing.Contains(prefab)) continue;
                _catalog.Entries.Add(new PoolCatalogEntry { AssetKey = prefab.name, Prefab = prefab });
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
                EditorUtility.DisplayDialog("Add selected prefabs",
                    "Select one or more prefabs in the Project window first. Prefabs already in the catalog are skipped.", "OK");
            }
        }

        [MenuItem("GameCore/Pooling/Pool Monitor", false, 22)]
        private static void OpenTab() => GameCoreDashboardWindow.Open("core.pool");
    }
}
#endif
