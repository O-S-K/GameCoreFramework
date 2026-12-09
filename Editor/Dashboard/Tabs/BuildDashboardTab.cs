#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using GameCore.Editor.Build;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// Build Profiles &amp; CI Pipeline tab inside GameCore Studio Hub.
    /// Manages Dev/Staging/Prod BuildProfileSO assets, runs pre-build environment checks,
    /// triggers 1-click local builds, and copies Jenkins/GitHub Actions CLI commands.
    /// </summary>
    public sealed class BuildDashboardTab : IGameCoreDashboardTab
    {
        private readonly List<GameCoreBuildProfileSO> _profiles = new List<GameCoreBuildProfileSO>();
        private int _selectedIndex;
        private UnityEditor.Editor _profileEditor;
        private BuildValidationReport _lastReport;

        public string Id => "prod.build";
        public string Title => "Build & Release";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Production;
        public int Order => 10;

        public string BadgeText
        {
            get
            {
                if (_profiles.Count == 0) return "SETUP";
                if (_lastReport == null) return $"{_profiles.Count} PROFILES";
                if (_lastReport.ErrorCount > 0) return $"{_lastReport.ErrorCount} ERR";
                if (_lastReport.WarningCount > 0) return $"{_lastReport.WarningCount} WARN";
                return "READY";
            }
        }

        public void OnEnable()
        {
            RefreshProfiles();
        }

        public void OnDisable()
        {
            DestroyInspector();
        }

        public void OnInspectorUpdate() { }

        private void DestroyInspector()
        {
            if (_profileEditor != null)
            {
                UnityEngine.Object.DestroyImmediate(_profileEditor);
                _profileEditor = null;
            }
        }

        private void RefreshProfiles()
        {
            _profiles.Clear();
            string[] guids = AssetDatabase.FindAssets("t:GameCoreBuildProfileSO");
            for (int i = 0; i < guids.Length; i++)
            {
                var p = AssetDatabase.LoadAssetAtPath<GameCoreBuildProfileSO>(AssetDatabase.GUIDToAssetPath(guids[i]));
                if (p != null) _profiles.Add(p);
            }
            _profiles.Sort((a, b) => a.Environment.CompareTo(b.Environment));
            _selectedIndex = Mathf.Clamp(_selectedIndex, 0, Math.Max(0, _profiles.Count - 1));
            DestroyInspector();
            _lastReport = _profiles.Count > 0 ? GameCoreBuildRunner.ValidateProfile(_profiles[_selectedIndex]) : null;
        }

        public void OnGUI()
        {
            GameCoreDashboardStyles.BeginCard(
                "Build Profiles (Dev / Staging / Prod)",
                "Declarative build presets with automatic Scripting Define switching, pre-build validation, and headless CI support.");

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Create Default Dev / Staging / Prod Profiles", GUILayout.Height(26f)))
            {
                GameCoreBuildRunner.CreateDefaultProfiles();
                RefreshProfiles();
            }
            if (GUILayout.Button("Refresh", GUILayout.Width(80f), GUILayout.Height(26f)))
                RefreshProfiles();
            EditorGUILayout.EndHorizontal();

            if (_profiles.Count == 0)
            {
                EditorGUILayout.Space(4f);
                EditorGUILayout.HelpBox("No GameCoreBuildProfileSO assets found yet. Click 'Create Default Dev / Staging / Prod Profiles' to generate them.", MessageType.Info);
                GameCoreDashboardStyles.EndCard();
                return;
            }

            EditorGUILayout.Space(6f);
            EditorGUILayout.BeginHorizontal();
            for (int i = 0; i < _profiles.Count; i++)
            {
                var p = _profiles[i];
                var prevBg = GUI.backgroundColor;
                if (i == _selectedIndex) GUI.backgroundColor = new Color(0.32f, 0.70f, 1f);
                if (GUILayout.Button($"{p.ProfileName} ({p.Environment})", GUILayout.Height(24f)))
                {
                    _selectedIndex = i;
                    DestroyInspector();
                    _lastReport = GameCoreBuildRunner.ValidateProfile(p);
                }
                GUI.backgroundColor = prevBg;
            }
            EditorGUILayout.EndHorizontal();

            var activeProfile = _profiles[_selectedIndex];
            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("Resolved Output Path", GameCoreBuildRunner.ResolveOutputPath(activeProfile), GameCoreDashboardStyles.MutedLabel);

            EditorGUILayout.Space(6f);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Run Pre-Build Validation", GUILayout.Height(28f)))
                _lastReport = GameCoreBuildRunner.ValidateProfile(activeProfile);

            using (new EditorGUI.DisabledScope(_lastReport != null && !_lastReport.CanBuild))
            {
                if (GUILayout.Button($"Build {activeProfile.ProfileName} Locally", GUILayout.Height(28f)))
                {
                    if (EditorUtility.DisplayDialog(
                        "GameCore Build",
                        $"Build '{activeProfile.ProfileName}' ({activeProfile.TargetPlatform}) to:\n{GameCoreBuildRunner.ResolveOutputPath(activeProfile)}?",
                        "Build",
                        "Cancel"))
                    {
                        GameCoreBuildRunner.Build(activeProfile);
                    }
                }
            }

            if (GUILayout.Button("Copy CI CLI Command", GUILayout.Width(150f), GUILayout.Height(28f)))
            {
                string cmd = $"Unity -quit -batchmode -projectPath . -executeMethod GameCore.Editor.Build.GameCoreBuildCLI.BuildFromCommandLine -profile {activeProfile.ProfileName}";
                EditorGUIUtility.systemCopyBuffer = cmd;
                Debug.Log($"[GameCore Build] Copied CLI command:\n{cmd}");
            }
            EditorGUILayout.EndHorizontal();

            GameCoreDashboardStyles.EndCard();

            if (_lastReport != null)
            {
                GameCoreDashboardStyles.BeginCard(
                    "Pre-Build Environment Check",
                    $"Errors: {_lastReport.ErrorCount}  •  Warnings: {_lastReport.WarningCount}");

                for (int i = 0; i < _lastReport.Items.Count; i++)
                {
                    var item = _lastReport.Items[i];
                    if (item.Severity == BuildValidationSeverity.Pass)
                    {
                        EditorGUILayout.LabelField($"[PASS] {item.Message}", GameCoreDashboardStyles.MutedLabel);
                    }
                    else
                    {
                        var type = item.Severity == BuildValidationSeverity.Error ? MessageType.Error : MessageType.Warning;
                        EditorGUILayout.HelpBox($"[{item.Code}] {item.Message}", type);
                    }
                }
                GameCoreDashboardStyles.EndCard();
            }

            GameCoreDashboardStyles.BeginCard("Profile Configuration", null);
            if (_profileEditor == null)
                _profileEditor = UnityEditor.Editor.CreateEditor(activeProfile);
            _profileEditor?.OnInspectorGUI();
            GameCoreDashboardStyles.EndCard();
        }
    }
}
#endif
