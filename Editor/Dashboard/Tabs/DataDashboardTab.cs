#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using GameCore.Data;
using GameCore.Editor.Data;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// Data Pipeline (CSV / Google Sheets -> Baked ScriptableObject) tab inside GameCore Studio Hub.
    /// Lists all DataTableBaseSO assets, triggers single or project-wide bakes, and displays full multi-error reports.
    /// </summary>
    public sealed class DataDashboardTab : IGameCoreDashboardTab
    {
        private readonly List<DataTableBaseSO> _tables = new List<DataTableBaseSO>();
        private readonly List<DataBakeReport> _lastReports = new List<DataBakeReport>();

        public string Id => "prod.data";
        public string Title => "Data Tables & Baker";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Production;
        public int Order => 20;

        public string BadgeText
        {
            get
            {
                int errs = 0;
                for (int i = 0; i < _lastReports.Count; i++) errs += _lastReports[i].Errors.Count;
                if (errs > 0) return $"{errs} ERR";
                return _tables.Count > 0 ? $"{_tables.Count} TABLES" : "EMPTY";
            }
        }

        public void OnEnable()
        {
            RefreshTables();
        }

        public void OnDisable() { }
        public void OnInspectorUpdate() { }

        private void RefreshTables()
        {
            _tables.Clear();
            string[] guids = AssetDatabase.FindAssets("t:DataTableBaseSO");
            for (int i = 0; i < guids.Length; i++)
            {
                var t = AssetDatabase.LoadAssetAtPath<DataTableBaseSO>(AssetDatabase.GUIDToAssetPath(guids[i]));
                if (t != null) _tables.Add(t);
            }
            _tables.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
        }

        public void OnGUI()
        {
            GameCoreDashboardStyles.BeginCard(
                "CSV / Google Sheets → ScriptableObject Data Pipeline",
                "Zero-dependency typed DataTableSO baker with O(1) runtime lookup, A/B variant overrides, and full single-pass error reporting.");

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Bake All Tables", GUILayout.Height(26f)))
            {
                RefreshTables();
                _lastReports.Clear();
                _lastReports.AddRange(DataTableBaker.BakeAllInProject());
            }
            if (GUILayout.Button("Create DataCatalogSO", GUILayout.Height(26f)))
            {
                CreateDataCatalog();
            }
            if (GUILayout.Button("Refresh", GUILayout.Width(80f), GUILayout.Height(26f)))
                RefreshTables();
            EditorGUILayout.EndHorizontal();

            GameCoreDashboardStyles.EndCard();

            GameCoreDashboardStyles.BeginCard(
                $"Discovered Data Tables ({_tables.Count})",
                "Subclass DataTableSO<TKey, TRow> to add new typed tables; map columns with [DataColumn].");

            if (_tables.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "No DataTableBaseSO assets found yet. Create a subclass of DataTableSO<TKey, TRow> and an asset to start baking from CSV or Google Sheets.",
                    MessageType.Info);
            }
            else
            {
                for (int i = 0; i < _tables.Count; i++)
                {
                    var t = _tables[i];
                    EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
                    EditorGUILayout.BeginVertical();
                    EditorGUILayout.LabelField($"{t.name}  ({t.TotalRowCount} rows)", EditorStyles.boldLabel);
                    string src = !string.IsNullOrWhiteSpace(t.SourceCsvPath)
                        ? $"CSV: {t.SourceCsvPath}"
                        : (!string.IsNullOrWhiteSpace(t.GoogleSheetCsvUrl) ? $"Sheet URL: {t.GoogleSheetCsvUrl}" : "(No source configured)");
                    EditorGUILayout.LabelField($"{src}  •  Baked: {(string.IsNullOrEmpty(t.LastBakedUtc) ? "Never" : t.LastBakedUtc)}",
                        GameCoreDashboardStyles.MutedLabel);
                    EditorGUILayout.EndVertical();

                    if (GUILayout.Button("Select", GUILayout.Width(58f), GUILayout.Height(26f)))
                    {
                        Selection.activeObject = t;
                        EditorGUIUtility.PingObject(t);
                    }
                    using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(t.SourceCsvPath)))
                    {
                        if (GUILayout.Button("Bake CSV", GUILayout.Width(76f), GUILayout.Height(26f)))
                        {
                            _lastReports.Clear();
                            _lastReports.Add(DataTableBaker.BakeFromLocalCsv(t));
                        }
                    }
                    using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(t.GoogleSheetCsvUrl)))
                    {
                        if (GUILayout.Button("Pull Sheet", GUILayout.Width(78f), GUILayout.Height(26f)))
                        {
                            _lastReports.Clear();
                            _lastReports.Add(DataTableBaker.BakeFromGoogleSheetSync(t));
                        }
                    }
                    EditorGUILayout.EndHorizontal();
                }
            }

            GameCoreDashboardStyles.EndCard();

            if (_lastReports.Count > 0)
            {
                GameCoreDashboardStyles.BeginCard("Last Bake Report", null);
                for (int i = 0; i < _lastReports.Count; i++)
                {
                    var r = _lastReports[i];
                    if (r.Success)
                    {
                        EditorGUILayout.HelpBox(
                            $"[PASS] {r.TableName}: baked {r.RowCount} row(s) cleanly (hash: {r.ContentHash}).",
                            MessageType.Info);
                    }
                    else
                    {
                        EditorGUILayout.HelpBox(
                            $"[FAILED] {r.TableName}: {r.Errors.Count} error(s) found:\n• " + string.Join("\n• ", r.Errors),
                            MessageType.Error);
                    }

                    for (int w = 0; w < r.Warnings.Count; w++)
                        EditorGUILayout.HelpBox(r.Warnings[w], MessageType.Warning);
                }
                GameCoreDashboardStyles.EndCard();
            }
        }

        private static void CreateDataCatalog()
        {
            const string folder = "Assets/Configs/GameCore";
            if (!Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
                AssetDatabase.Refresh();
            }
            string path = AssetDatabase.GenerateUniqueAssetPath($"{folder}/DataCatalogSO.asset");
            var catalog = ScriptableObject.CreateInstance<DataCatalogSO>();
            AssetDatabase.CreateAsset(catalog, path);
            AssetDatabase.SaveAssets();
            Selection.activeObject = catalog;
            EditorGUIUtility.PingObject(catalog);
        }
    }
}
#endif
