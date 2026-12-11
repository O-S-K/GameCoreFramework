#if UNITY_EDITOR
using System;
using System.IO;
using GameCore.Abstractions;
using GameCore.Editor.Performance;
using GameCore.Performance;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// Performance &amp; Device Tiers tab inside GameCore Studio Hub.
    /// Inspects current hardware classification, edits PerformanceProfileSO, and simulates Low/Mid/High/Ultra tiers.
    /// </summary>
    public sealed class PerformanceDashboardTab : IGameCoreDashboardTab
    {
        private PerformanceProfileSO _profile;
        private UnityEditor.Editor _profileEditor;
        private DeviceHardwareSpecs _currentSpecs;
        private DeviceTier _detectedTier;
        private PerfAuditReport _auditReport;
        private Vector2 _auditScroll;

        public string Id => "prod.performance";
        public string Title => "Performance & Tiers";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Production;
        public int Order => 0;

        public string BadgeText
        {
            get
            {
                if (Application.isPlaying && Core.TryGet<IPerformanceService>(out var perf))
                    return perf.ActiveTier.ToString().ToUpperInvariant();
                return _detectedTier.ToString().ToUpperInvariant();
            }
        }

        public void OnEnable()
        {
            _currentSpecs = DeviceHardwareSpecs.CaptureCurrentDevice();
            _detectedTier = DeviceTierClassifier.Classify(in _currentSpecs);
            FindFirstProfile();
        }

        public void OnDisable()
        {
            if (_profileEditor != null)
            {
                UnityEngine.Object.DestroyImmediate(_profileEditor);
                _profileEditor = null;
            }
        }

        public void OnInspectorUpdate() { }

        private void FindFirstProfile()
        {
            string[] guids = AssetDatabase.FindAssets("t:PerformanceProfileSO");
            if (guids.Length > 0)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[0]);
                _profile = AssetDatabase.LoadAssetAtPath<PerformanceProfileSO>(path);
            }
        }

        public void OnGUI()
        {
            DrawHardwareClassificationCard();
            DrawLiveControlsCard();
            DrawPerformanceAuditorCard();
            DrawProfileAssetCard();
        }

        private void DrawPerformanceAuditorCard()
        {
            GameCoreDashboardStyles.BeginCard(
                "Project Performance Auditor (GPU Instancing • UI Outline • Pool Caps)",
                "Scans project assets for common mobile/horde FPS killers and provides safe 1-click Auto-Fix.");

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Scan Project (Assets/)", GUILayout.Height(26f), GUILayout.Width(170f)))
                _auditReport = ProjectPerformanceAuditor.RunAudit("Assets");

            using (new EditorGUI.DisabledScope(_auditReport == null || _auditReport.AutoFixableCount == 0))
            {
                var prevBg = GUI.backgroundColor;
                if (_auditReport != null && _auditReport.AutoFixableCount > 0)
                    GUI.backgroundColor = new Color(0.32f, 0.78f, 0.44f);
                if (GUILayout.Button($"Auto-Fix Safe ({(_auditReport != null ? _auditReport.AutoFixableCount : 0)})", GUILayout.Height(26f), GUILayout.Width(155f)))
                {
                    int fixedCount = ProjectPerformanceAuditor.AutoFixSafeIssues("Assets");
                    Debug.Log($"[GameCore Performance Auditor] Auto-fixed {fixedCount} asset(s).");
                    _auditReport = ProjectPerformanceAuditor.RunAudit("Assets");
                }
                GUI.backgroundColor = prevBg;
            }

            GUILayout.FlexibleSpace();
            if (_auditReport != null)
            {
                bool clean = _auditReport.CriticalCount == 0 && _auditReport.WarningCount == 0;
                GameCoreDashboardStyles.DrawStatusPill(
                    clean ? "CLEAN" : $"{_auditReport.CriticalCount} CRIT • {_auditReport.WarningCount} WARN",
                    clean ? new Color(0.18f, 0.62f, 0.34f) : new Color(0.76f, 0.44f, 0.14f));
            }
            EditorGUILayout.EndHorizontal();

            if (_auditReport != null)
            {
                EditorGUILayout.Space(4f);
                EditorGUILayout.LabelField(
                    $"Scanned {_auditReport.MaterialsScanned} Materials  •  {_auditReport.PrefabsScanned} Prefabs  •  {_auditReport.PoolCatalogsScanned} PoolCatalogs  •  {_auditReport.Issues.Count} finding(s)",
                    EditorStyles.miniLabel);

                if (_auditReport.Issues.Count == 0)
                {
                    EditorGUILayout.HelpBox("No GPU Instancing, UI Outline, or PoolCatalogSO performance issues detected!", MessageType.Info);
                }
                else
                {
                    _auditScroll = EditorGUILayout.BeginScrollView(_auditScroll, GUILayout.MaxHeight(200f));
                    for (int i = 0; i < _auditReport.Issues.Count; i++)
                    {
                        var issue = _auditReport.Issues[i];
                        EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
                        string badge = issue.Severity == PerfAuditSeverity.Critical ? "[CRIT]" : (issue.Severity == PerfAuditSeverity.Warning ? "[WARN]" : "[INFO]");
                        EditorGUILayout.LabelField($"{badge} [{issue.Category}] {issue.Message}", EditorStyles.wordWrappedMiniLabel);
                        if (!string.IsNullOrEmpty(issue.AssetPath) && GUILayout.Button("Ping", GUILayout.Width(44f), GUILayout.Height(18f)))
                        {
                            var obj = AssetDatabase.LoadMainAssetAtPath(issue.AssetPath);
                            if (obj != null)
                            {
                                Selection.activeObject = obj;
                                EditorGUIUtility.PingObject(obj);
                            }
                        }
                        EditorGUILayout.EndHorizontal();
                    }
                    EditorGUILayout.EndScrollView();
                }
            }

            GameCoreDashboardStyles.EndCard();
        }

        private void DrawHardwareClassificationCard()
        {
            GameCoreDashboardStyles.BeginCard(
                "Current Machine Hardware Classification",
                "Uses DeviceTierClassifier (RAM, VRAM, CPU cores, GPU family) to assign Low / Medium / High / Ultra.");

            EditorGUILayout.LabelField("GPU", _currentSpecs.GraphicsDeviceName);
            EditorGUILayout.LabelField("RAM / VRAM / Cores",
                $"{_currentSpecs.SystemMemoryMB} MB RAM  •  {_currentSpecs.GraphicsMemoryMB} MB VRAM  •  {_currentSpecs.ProcessorCount} CPU cores");

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Detected Tier", EditorStyles.boldLabel, GUILayout.Width(140f));
            GameCoreDashboardStyles.DrawStatusPill(_detectedTier.ToString().ToUpperInvariant(), new Color(0.18f, 0.50f, 0.72f));
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            GameCoreDashboardStyles.EndCard();
        }

        private void DrawLiveControlsCard()
        {
            GameCoreDashboardStyles.BeginCard(
                "Live PlayMode Tier & Thermal Guard",
                Application.isPlaying ? "Test Low/Mid/High/Ultra presets and Adaptive FPS Guard live." : "Enter PlayMode to switch Device Tiers live.");

            if (!Application.isPlaying || !Core.TryGet<IPerformanceService>(out var perf))
            {
                EditorGUILayout.HelpBox(
                    Application.isPlaying
                        ? "IPerformanceService is not registered in this scene (enable Performance on GameCoreRoot)."
                        : "Enter PlayMode to control IPerformanceService live.",
                    MessageType.Info);
                GameCoreDashboardStyles.EndCard();
                return;
            }

            EditorGUILayout.LabelField("Active Tier", $"{perf.ActiveTier} (Detected: {perf.DetectedTier})");
            EditorGUILayout.LabelField("Target FPS / Smoothed FPS", $"{perf.TargetFrameRate} FPS  /  {perf.SmoothedFps:0.0} FPS");
            EditorGUILayout.LabelField("Render Scale", $"{perf.RenderScale:0.00}x");
            EditorGUILayout.LabelField("Battery Saver", perf.BatterySaverActive ? "ACTIVE" : "OFF");

            EditorGUILayout.Space(4f);
            EditorGUILayout.BeginHorizontal();
            foreach (DeviceTier tier in Enum.GetValues(typeof(DeviceTier)))
            {
                var prevBg = GUI.backgroundColor;
                if (perf.ActiveTier == tier) GUI.backgroundColor = new Color(0.32f, 0.70f, 1f);
                if (GUILayout.Button(tier.ToString(), GUILayout.Height(24f)))
                    perf.SetTier(tier, persist: false);
                GUI.backgroundColor = prevBg;
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(4f);
            EditorGUILayout.BeginHorizontal();
            bool guard = EditorGUILayout.ToggleLeft("Adaptive FPS/Thermal Guard", perf.AdaptiveGuardEnabled, GUILayout.Width(200f));
            if (guard != perf.AdaptiveGuardEnabled) perf.SetAdaptiveGuardEnabled(guard);

            bool saver = EditorGUILayout.ToggleLeft("Battery Saver Mode", perf.BatterySaverActive, GUILayout.Width(160f));
            if (saver != perf.BatterySaverActive) perf.SetBatterySaver(saver);
            EditorGUILayout.EndHorizontal();

            GameCoreDashboardStyles.EndCard();
        }

        private void DrawProfileAssetCard()
        {
            GameCoreDashboardStyles.BeginCard(
                "Performance Profile Asset (PerformanceProfileSO)",
                "Configure per-tier FPS, Quality Level, RenderScale, Adaptive Guard thresholds, and Editor simulation.");

            EditorGUILayout.BeginHorizontal();
            var nextProfile = (PerformanceProfileSO)EditorGUILayout.ObjectField("Active Profile", _profile, typeof(PerformanceProfileSO), false);
            if (nextProfile != _profile)
            {
                _profile = nextProfile;
                if (_profileEditor != null)
                {
                    UnityEngine.Object.DestroyImmediate(_profileEditor);
                    _profileEditor = null;
                }
            }

            if (GUILayout.Button("Create Default Profile", GUILayout.Width(155f)))
                CreateDefaultProfileAsset();
            EditorGUILayout.EndHorizontal();

            if (_profile != null)
            {
                EditorGUILayout.Space(6f);
                if (_profileEditor == null)
                    _profileEditor = UnityEditor.Editor.CreateEditor(_profile);
                _profileEditor?.OnInspectorGUI();
            }

            GameCoreDashboardStyles.EndCard();
        }

        private void CreateDefaultProfileAsset()
        {
            const string folder = "Assets/Configs/GameCore";
            if (!Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
                AssetDatabase.Refresh();
            }

            string path = AssetDatabase.GenerateUniqueAssetPath($"{folder}/PerformanceProfileSO.asset");
            var asset = ScriptableObject.CreateInstance<PerformanceProfileSO>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            _profile = asset;
            if (_profileEditor != null)
            {
                UnityEngine.Object.DestroyImmediate(_profileEditor);
                _profileEditor = null;
            }
            Selection.activeObject = asset;
            EditorGUIUtility.PingObject(asset);
            Debug.Log($"[GameCore Hub] Created PerformanceProfileSO at {path}");
        }
    }
}
#endif
