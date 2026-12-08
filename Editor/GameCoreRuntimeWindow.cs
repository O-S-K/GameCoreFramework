#if UNITY_EDITOR
using System;
using System.IO;
using GameCore.Abstractions;
using GameCore.Audio;
using GameCore.Kernel;
using GameCore.Pooling;
using GameCore.UI;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor
{
    /// <summary>
    /// Lightweight zero-Odin Editor window for inspecting live Runtime services and creating Catalog ScriptableObjects.
    /// </summary>
    public sealed class GameCoreRuntimeWindow : EditorWindow
    {
        private Vector2 _scroll;
        private string _catalogFolder = "Assets/Configs/GameCore";

        [MenuItem("GameCore/Runtime Inspector & Setup")]
        public static void Open()
        {
            var win = GetWindow<GameCoreRuntimeWindow>("GameCore Inspector");
            win.minSize = new Vector2(420f, 480f);
            win.Show();
        }

        private void OnInspectorUpdate()
        {
            if (Application.isPlaying)
                Repaint();
        }

        private void OnGUI()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            DrawCatalogCreators();
            EditorGUILayout.Space(12f);
            DrawRuntimeDiagnostics();

            EditorGUILayout.EndScrollView();
        }

        private void DrawCatalogCreators()
        {
            EditorGUILayout.LabelField("Quick Catalog Creation (Zero-Odin)", EditorStyles.boldLabel);
            _catalogFolder = EditorGUILayout.TextField("Output Folder", _catalogFolder);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Create UICatalogSO"))
                CreateAsset<UICatalogSO>("UICatalogSO.asset");
            if (GUILayout.Button("Create AudioLibrarySO"))
                CreateAsset<AudioLibrarySO>("AudioLibrarySO.asset");
            if (GUILayout.Button("Create PoolCatalogSO"))
                CreateAsset<PoolCatalogSO>("PoolCatalogSO.asset");
            EditorGUILayout.EndHorizontal();
        }

        private void DrawRuntimeDiagnostics()
        {
            EditorGUILayout.LabelField("Runtime Diagnostics", EditorStyles.boldLabel);

            if (!Application.isPlaying)
            {
                EditorGUILayout.HelpBox("Enter Play Mode to inspect active ServiceContainer scopes, TickRunner, UI views, and Pools.", MessageType.Info);
                return;
            }

            var root = GameCoreContext.RootContainer;
            if (root == null)
            {
                EditorGUILayout.HelpBox("GameCoreContext.RootContainer is null. Add an AppBootstrapper to your boot scene.", MessageType.Warning);
                return;
            }

            // TickRunner
            if (root.TryResolve<TickRunner>(out var tick))
            {
                EditorGUILayout.LabelField("TickRunner", EditorStyles.boldLabel);
                EditorGUILayout.LabelField($"Paused: {tick.IsPaused} | TimeScale: {tick.TimeScale:0.00} | Scaled: {tick.TickableCount} | Unscaled: {tick.UnscaledTickableCount}");
            }

            // Pool stats
            if (root.TryResolve<IPrefabPoolService>(out var poolObj) && poolObj is PrefabPoolService pool)
            {
                EditorGUILayout.Space(6f);
                EditorGUILayout.LabelField($"Active Pooled Instances: {pool.ActiveInstanceCount}");
            }

            // UI Views
            if (root.TryResolve<IUIService>(out var uiObj) && uiObj is UIService ui)
            {
                EditorGUILayout.Space(6f);
                EditorGUILayout.LabelField("Cached UI Views", EditorStyles.boldLabel);
                foreach (var kv in ui.GetOpenViewsSnapshot())
                    EditorGUILayout.LabelField($"  • {kv.Key.Name} — {(kv.Value ? "OPEN" : "Hidden")}");
            }

            // Registered Services
            EditorGUILayout.Space(8f);
            EditorGUILayout.LabelField($"Root Scope Contracts ({root.GetRegisteredContracts().Count})", EditorStyles.boldLabel);
            foreach (var type in root.GetRegisteredContracts())
                EditorGUILayout.LabelField($"  • {type.Name}");

            if (root.Children.Count > 0)
            {
                EditorGUILayout.Space(6f);
                EditorGUILayout.LabelField($"Active Child Scopes: {root.Children.Count}", EditorStyles.boldLabel);
                for (int i = 0; i < root.Children.Count; i++)
                {
                    var child = root.Children[i];
                    EditorGUILayout.LabelField($"  Child Scope #{i + 1} ({child.GetRegisteredContracts().Count} contracts)");
                    foreach (var type in child.GetRegisteredContracts())
                        EditorGUILayout.LabelField($"      - {type.Name}");
                }
            }
        }

        private void CreateAsset<T>(string fileName) where T : ScriptableObject
        {
            if (!Directory.Exists(_catalogFolder))
                Directory.CreateDirectory(_catalogFolder);

            string path = AssetDatabase.GenerateUniqueAssetPath(Path.Combine(_catalogFolder, fileName).Replace("\\", "/"));
            var asset = CreateInstance<T>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            EditorUtility.FocusProjectWindow();
            Selection.activeObject = asset;
            Debug.Log($"[GameCore] Created {typeof(T).Name} at {path}");
        }
    }
}
#endif
