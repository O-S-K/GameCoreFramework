#if UNITY_EDITOR
using System;
using System.IO;
using GameCore.Abstractions;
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
            DrawProfileAssetCard();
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
