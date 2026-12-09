#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameCore.Abstractions;
using GameCore.Audio;
using GameCore.Kernel;
using GameCore.Pooling;
using GameCore.UI;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// Core Overview & Quick Setup tab inside GameCore Studio Hub.
    /// Shows installed GameCore UPM packages, quick catalog creators, and live Runtime service diagnostics.
    /// </summary>
    public sealed class OverviewDashboardTab : IGameCoreDashboardTab
    {
        private string _catalogFolder = "Assets/Configs/GameCore";
        private readonly List<UnityEditor.PackageManager.PackageInfo> _installedPackages = new List<UnityEditor.PackageManager.PackageInfo>();

        public string Id => "core.overview";
        public string Title => "Overview & Setup";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 0;
        public string BadgeText => Application.isPlaying ? "LIVE" : "OK";

        public void OnEnable()
        {
            RefreshPackages();
        }

        public void OnDisable() { }
        public void OnInspectorUpdate() { }

        private void RefreshPackages()
        {
            _installedPackages.Clear();
            try
            {
                var all = UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages();
                foreach (var pkg in all)
                {
                    if (pkg.name.StartsWith("com.gamecore.", StringComparison.OrdinalIgnoreCase))
                        _installedPackages.Add(pkg);
                }
                _installedPackages.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            }
            catch { }
        }

        public void OnGUI()
        {
            DrawInstalledPackagesCard();
            DrawQuickCatalogCard();
            DrawRuntimeDiagnosticsCard();
        }

        private void DrawInstalledPackagesCard()
        {
            GameCoreDashboardStyles.BeginCard(
                "Installed GameCore Packages",
                "Zero-dependency modular UPM ecosystem. Each package auto-registers its own Hub tab.");

            if (_installedPackages.Count == 0)
            {
                EditorGUILayout.HelpBox("No com.gamecore.* UPM packages detected.", MessageType.Info);
            }
            else
            {
                for (int i = 0; i < _installedPackages.Count; i++)
                {
                    var pkg = _installedPackages[i];
                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.LabelField(pkg.displayName, EditorStyles.boldLabel, GUILayout.Width(210f));
                    EditorGUILayout.LabelField(pkg.name, GameCoreDashboardStyles.MutedLabel, GUILayout.Width(190f));
                    GameCoreDashboardStyles.DrawStatusPill($"v{pkg.version}", new Color(0.18f, 0.50f, 0.34f));
                    GUILayout.FlexibleSpace();
                    EditorGUILayout.LabelField(pkg.source.ToString(), EditorStyles.miniLabel, GUILayout.Width(68f));
                    EditorGUILayout.EndHorizontal();
                }
            }

            EditorGUILayout.Space(4f);
            if (GUILayout.Button("Refresh Installed Packages", GUILayout.Width(190f)))
                RefreshPackages();

            GameCoreDashboardStyles.EndCard();
        }

        private void DrawQuickCatalogCard()
        {
            GameCoreDashboardStyles.BeginCard(
                "Quick Catalog Creation (Zero-Odin)",
                "Create standard ScriptableObject catalogs for UI, Audio, and Object Pooling.");

            _catalogFolder = EditorGUILayout.TextField("Output Folder", _catalogFolder);
            EditorGUILayout.Space(4f);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Create UICatalogSO"))
                CreateAsset<UICatalogSO>("UICatalogSO.asset");
            if (GUILayout.Button("Create AudioLibrarySO"))
                CreateAsset<AudioLibrarySO>("AudioLibrarySO.asset");
            if (GUILayout.Button("Create PoolCatalogSO"))
                CreateAsset<PoolCatalogSO>("PoolCatalogSO.asset");
            EditorGUILayout.EndHorizontal();

            GameCoreDashboardStyles.EndCard();
        }

        private void DrawRuntimeDiagnosticsCard()
        {
            GameCoreDashboardStyles.BeginCard(
                "Live Runtime Diagnostics",
                Application.isPlaying ? "Real-time inspection of Core services in PlayMode." : "Enter PlayMode to inspect live Core services.");

            if (!Application.isPlaying)
            {
                EditorGUILayout.HelpBox("Not in PlayMode.", MessageType.None);
                GameCoreDashboardStyles.EndCard();
                return;
            }

            EditorGUILayout.LabelField("Core Ready", Core.IsReady ? "Yes" : "No");

            if (Core.TryGet<ITickService>(out var tick))
            {
                EditorGUILayout.LabelField("Tickables",
                    $"Update: {tick.TickableCount} | Fixed: {tick.FixedTickableCount} | Late: {tick.LateTickableCount} | Unscaled: {tick.UnscaledTickableCount} | Intervals: {tick.IntervalTaskCount}");
            }

            if (Core.TryGet<IUIService>(out var ui))
                EditorGUILayout.LabelField("UI Service", $"Registered ({ui.GetType().Name})");

            if (Core.TryGet<IPrefabPoolService>(out var pool))
                EditorGUILayout.LabelField("Pool Service", $"Registered ({pool.GetType().Name})");

            if (Core.TryGet<IAudioService>(out var audio))
                EditorGUILayout.LabelField("Audio Service", $"Registered ({audio.GetType().Name})");

            if (Core.TryGet<ISceneLoader>(out var scene))
                EditorGUILayout.LabelField("Scene Loader", $"Registered ({scene.GetType().Name})");

            if (Core.TryGet<IStorageService>(out var storage))
                EditorGUILayout.LabelField("Storage Service", $"Registered ({storage.GetType().Name})");

            if (Core.TryGet<IPerformanceService>(out var perf))
                EditorGUILayout.LabelField("Performance", $"Tier={perf.ActiveTier} (Detected={perf.DetectedTier}) | TargetFPS={perf.TargetFrameRate} | Scale={perf.RenderScale:0.00}");

            GameCoreDashboardStyles.EndCard();
        }

        private void CreateAsset<T>(string fileName) where T : ScriptableObject
        {
            if (string.IsNullOrWhiteSpace(_catalogFolder))
                _catalogFolder = "Assets/Configs/GameCore";

            if (!Directory.Exists(_catalogFolder))
            {
                Directory.CreateDirectory(_catalogFolder);
                AssetDatabase.Refresh();
            }

            string path = AssetDatabase.GenerateUniqueAssetPath(Path.Combine(_catalogFolder, fileName).Replace("\\", "/"));
            var asset = ScriptableObject.CreateInstance<T>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            Selection.activeObject = asset;
            EditorGUIUtility.PingObject(asset);
            Debug.Log($"[GameCore Hub] Created {typeof(T).Name} at {path}");
        }
    }
}
#endif
