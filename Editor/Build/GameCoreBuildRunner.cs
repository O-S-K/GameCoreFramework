#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace GameCore.Editor.Build
{
    /// <summary>
    /// Validates and builds <see cref="GameCoreBuildProfileSO"/> profiles. Player settings changed for a build
    /// (defines, scripting backend, app bundle) are restored afterwards; only the bumped version code is kept.
    /// </summary>
    public static class GameCoreBuildRunner
    {
        public const string DefaultProfileFolder = "Assets/Configs/GameCore/BuildProfiles";

        // ------------------------------------------------------------------ profiles

        /// <summary>Creates (or loads) Dev, Staging and Prod profiles in <paramref name="folder"/>.</summary>
        public static GameCoreBuildProfileSO[] CreateDefaultProfiles(string folder = DefaultProfileFolder)
        {
            if (string.IsNullOrEmpty(folder)) folder = DefaultProfileFolder;
            EnsureFolder(folder);
            var result = new List<GameCoreBuildProfileSO>(3);
            foreach (BuildEnvironmentKind env in Enum.GetValues(typeof(BuildEnvironmentKind)))
            {
                string path = $"{folder}/BuildProfile_{env}.asset";
                var profile = AssetDatabase.LoadAssetAtPath<GameCoreBuildProfileSO>(path);
                if (profile == null)
                {
                    profile = ScriptableObject.CreateInstance<GameCoreBuildProfileSO>();
                    GameCoreBuildProfileSO.ApplyPreset(profile, env);
                    AssetDatabase.CreateAsset(profile, path);
                }
                result.Add(profile);
            }
            AssetDatabase.SaveAssets();
            return result.ToArray();
        }

        /// <summary>Every profile in the project, Dev first.</summary>
        public static List<GameCoreBuildProfileSO> FindProfiles()
        {
            var list = new List<GameCoreBuildProfileSO>();
            foreach (string guid in AssetDatabase.FindAssets("t:" + nameof(GameCoreBuildProfileSO)))
            {
                var p = AssetDatabase.LoadAssetAtPath<GameCoreBuildProfileSO>(AssetDatabase.GUIDToAssetPath(guid));
                if (p != null) list.Add(p);
            }
            list.Sort((a, b) => a.Environment != b.Environment ? a.Environment.CompareTo(b.Environment) : string.CompareOrdinal(a.ProfileName, b.ProfileName));
            return list;
        }

        /// <summary>Profile whose ProfileName (case-insensitive) or asset name matches; null when none.</summary>
        public static GameCoreBuildProfileSO FindProfile(string nameOrAssetName)
        {
            if (string.IsNullOrEmpty(nameOrAssetName)) return null;
            foreach (var p in FindProfiles())
                if (string.Equals(p.ProfileName, nameOrAssetName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.name, nameOrAssetName, StringComparison.OrdinalIgnoreCase))
                    return p;
            return null;
        }

        // ------------------------------------------------------------------ validation

        /// <summary>
        /// Pre-build checks. <paramref name="activeDefinesOverride"/> replaces the project's current defines for the
        /// target (tests, CI dry runs); the profile's DefinesToAdd/Remove are applied on top either way.
        /// </summary>
        public static BuildValidationReport ValidateProfile(GameCoreBuildProfileSO profile, string[] activeDefinesOverride = null)
        {
            var r = new BuildValidationReport { Profile = profile };
            if (profile == null) { r.Error("NO_PROFILE", "No build profile."); return r; }

            if (string.IsNullOrWhiteSpace(profile.ProfileName)) r.Error("PROFILE_NAME", "Profile name is empty (used in file names and by the CLI).");
            else r.Pass("PROFILE_NAME", $"Profile '{profile.ProfileName}' ({profile.Environment}).");

            var group = BuildPipeline.GetBuildTargetGroup(profile.TargetPlatform);
            if (!BuildPipeline.IsBuildTargetSupported(group, profile.TargetPlatform))
                r.Error("TARGET_NOT_INSTALLED", $"{profile.TargetPlatform} build support is not installed (Unity Hub > Installs > Add modules).");
            else r.Pass("TARGET", $"Target {profile.TargetPlatform} is installed.");

            int scenes = EnabledScenes().Length;
            if (scenes == 0) r.Error("NO_SCENES", "No enabled scene in Build Settings.");
            else r.Pass("SCENES", $"{scenes} scene(s) in Build Settings.");

            // Defines: what will be active during the build.
            var effective = EffectiveDefines(profile, activeDefinesOverride);
            var forbidden = (profile.ForbiddenDefines ?? Array.Empty<string>()).Where(d => !string.IsNullOrWhiteSpace(d) && effective.Contains(d.Trim())).ToList();
            if (forbidden.Count > 0) r.Error("FORBIDDEN_DEFINE", $"Forbidden define(s) still active: {string.Join(", ", forbidden)}. Remove them from DefinesToAdd or add them to DefinesToRemove.");
            else r.Pass("DEFINES", effective.Count == 0 ? "No scripting defines." : "Defines: " + string.Join(";", effective));

            bool prod = profile.Environment == BuildEnvironmentKind.Prod;
            bool mobile = profile.TargetPlatform == BuildTarget.Android || profile.TargetPlatform == BuildTarget.iOS;

            if (prod && (profile.DevelopmentBuild || profile.AllowDebugging))
                r.Error("PROD_DEVELOPMENT", "Prod profile has Development Build / Script Debugging on.");
            else if (prod) r.Pass("PROD_DEVELOPMENT", "Release build (no development / debugging).");
            if (!profile.DevelopmentBuild && profile.AllowDebugging)
                r.Warn("DEBUGGING_IGNORED", "Allow Debugging only works with Development Build.");

            if (mobile && prod && profile.ScriptingBackend != ScriptingImplementation.IL2CPP)
                r.Warn("PROD_MONO", "Prod mobile builds should use IL2CPP (faster, required for 64-bit on Google Play / iOS).");

            if (profile.TargetPlatform == BuildTarget.Android)
            {
                if (prod && !profile.BuildAppBundle) r.Warn("PROD_APK", "Google Play requires an .aab: enable Build App Bundle for Prod.");
                if (profile.ScriptingBackend == ScriptingImplementation.IL2CPP && (PlayerSettings.Android.targetArchitectures & AndroidArchitecture.ARM64) == 0)
                    r.Warn("NO_ARM64", "ARM64 is not in Player Settings > Target Architectures (required by Google Play).");

                if (prod && profile.RequireCustomKeystoreOnProd)
                {
                    if (!PlayerSettings.Android.useCustomKeystore || string.IsNullOrEmpty(PlayerSettings.Android.keystoreName))
                        r.Error("NO_KEYSTORE", "Prod requires a custom keystore (Player Settings > Publishing Settings).");
                    else if (!File.Exists(PlayerSettings.Android.keystoreName))
                        r.Error("KEYSTORE_MISSING", $"Keystore file not found: {PlayerSettings.Android.keystoreName}");
                    else
                    {
                        r.Pass("KEYSTORE", "Custom keystore: " + Path.GetFileName(PlayerSettings.Android.keystoreName));
                        if (string.IsNullOrEmpty(PlayerSettings.Android.keystorePass) || string.IsNullOrEmpty(PlayerSettings.Android.keyaliasPass))
                            r.Warn("KEYSTORE_PASSWORD", "Keystore / alias password is not set in this session; the build will fail to sign until it is.");
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(PlayerSettings.bundleVersion)) r.Error("NO_VERSION", "Player Settings > Version is empty.");
            else r.Pass("VERSION", $"Version {PlayerSettings.bundleVersion} ({VersionCode(profile.TargetPlatform)}).");

            if (string.IsNullOrWhiteSpace(profile.OutputDirectory)) r.Error("OUTPUT_DIR", "Output Directory is empty.");
            if (string.IsNullOrWhiteSpace(profile.OutputFileNamePattern)) r.Error("OUTPUT_NAME", "Output File Name Pattern is empty.");
            else
            {
                string path = ResolveOutputPath(profile);
                if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) r.Error("OUTPUT_PATH", "Output path has invalid characters: " + path);
                else r.Pass("OUTPUT", "Output: " + path);
            }

            if (profile.RunSecurityAuditIfInstalled) RunSecurityAudit(r, prod || profile.Environment == BuildEnvironmentKind.Staging);
            return r;
        }

        /// <summary>Defines active during a build of <paramref name="profile"/>: current (or override) minus DefinesToRemove plus DefinesToAdd.</summary>
        public static HashSet<string> EffectiveDefines(GameCoreBuildProfileSO profile, string[] activeDefinesOverride = null)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            IEnumerable<string> baseDefines = activeDefinesOverride ?? CurrentDefines(profile.TargetPlatform);
            foreach (var d in baseDefines) if (!string.IsNullOrWhiteSpace(d)) set.Add(d.Trim());
            // Remove first, then add: a define the profile explicitly adds is active even if it is also listed in
            // DefinesToRemove, so a forgotten "GAMECORE_DEBUG" in DefinesToAdd is caught by ForbiddenDefines.
            foreach (var d in profile.DefinesToRemove ?? Array.Empty<string>()) if (!string.IsNullOrWhiteSpace(d)) set.Remove(d.Trim());
            foreach (var d in profile.DefinesToAdd ?? Array.Empty<string>()) if (!string.IsNullOrWhiteSpace(d)) set.Add(d.Trim());
            return set;
        }

        private static string[] CurrentDefines(BuildTarget target)
        {
            var named = NamedBuildTarget.FromBuildTargetGroup(BuildPipeline.GetBuildTargetGroup(target));
            return PlayerSettings.GetScriptingDefineSymbols(named).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>Runs GameCore Security's audit through reflection (no hard dependency); its errors become build errors.</summary>
        private static void RunSecurityAudit(BuildValidationReport r, bool forRelease)
        {
            var auditor = Type.GetType("GameCore.Security.Editor.SecurityPreBuildAuditor, GameCore.Security.Editor");
            var run = auditor?.GetMethod("RunAudit", BindingFlags.Public | BindingFlags.Static);
            if (run == null) { r.Pass("SECURITY", "GameCore Security not installed: audit skipped."); return; }
            try
            {
                object report = run.Invoke(null, new object[] { forRelease });
                var findings = report?.GetType().GetField("Findings")?.GetValue(report) as System.Collections.IEnumerable;
                int errors = 0, warnings = 0;
                if (findings != null)
                    foreach (var f in findings)
                    {
                        var t = f.GetType();
                        string sev = t.GetField("Severity")?.GetValue(f)?.ToString() ?? "";
                        string code = t.GetField("Code")?.GetValue(f) as string ?? "SECURITY";
                        string title = t.GetField("Title")?.GetValue(f) as string ?? "";
                        if (sev == "Error") { errors++; r.Error("SECURITY_" + code, title); }
                        else if (sev == "Warning") { warnings++; r.Warn("SECURITY_" + code, title); }
                    }
                if (errors == 0) r.Pass("SECURITY", $"Security audit: 0 errors, {warnings} warning(s).");
            }
            catch (Exception ex)
            {
                r.Warn("SECURITY_AUDIT_FAILED", "Security audit threw: " + (ex.InnerException ?? ex).Message);
            }
        }

        // ------------------------------------------------------------------ output

        /// <summary>Where <paramref name="profile"/> writes its build (file, or folder for iOS / WebGL).</summary>
        public static string ResolveOutputPath(GameCoreBuildProfileSO profile)
        {
            if (profile == null) return "";
            string ext = Extension(profile);
            string name = (profile.OutputFileNamePattern ?? "{product}_{profile}")
                .Replace("{product}", Sanitize(PlayerSettings.productName))
                .Replace("{profile}", Sanitize(profile.ProfileName))
                .Replace("{version}", Sanitize(PlayerSettings.bundleVersion))
                .Replace("{code}", VersionCode(profile.TargetPlatform))
                .Replace("{platform}", profile.TargetPlatform.ToString())
                .Replace("{date}", DateTime.Now.ToString("yyyyMMdd-HHmm"))
                .Replace("{ext}", ext);
            if (string.IsNullOrEmpty(ext)) name = name.TrimEnd('.'); // folder outputs
            string dir = string.IsNullOrWhiteSpace(profile.OutputDirectory) ? "Builds" : profile.OutputDirectory;
            return Path.Combine(dir, profile.TargetPlatform.ToString(), name).Replace('\\', '/');
        }

        private static string Extension(GameCoreBuildProfileSO p) => p.TargetPlatform switch
        {
            BuildTarget.Android => p.BuildAppBundle ? "aab" : "apk",
            BuildTarget.StandaloneWindows or BuildTarget.StandaloneWindows64 => "exe",
            BuildTarget.StandaloneOSX => "app",
            BuildTarget.StandaloneLinux64 => "x86_64",
            _ => "" // iOS (Xcode project), WebGL and others build into a folder
        };

        private static string VersionCode(BuildTarget target) => target switch
        {
            BuildTarget.Android => PlayerSettings.Android.bundleVersionCode.ToString(),
            BuildTarget.iOS => PlayerSettings.iOS.buildNumber,
            _ => "0"
        };

        private static string Sanitize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "build";
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Replace(' ', '_');
        }

        // ------------------------------------------------------------------ build

        /// <summary>
        /// Validates, applies the profile, builds, restores the previous player settings. Returns Unity's report, or null
        /// when validation failed (the reasons are logged).
        /// </summary>
        public static BuildReport Build(GameCoreBuildProfileSO profile, string outputPathOverride = null)
        {
            var validation = ValidateProfile(profile);
            if (!validation.CanBuild)
            {
                Debug.LogError("[GameCore Build] " + validation);
                return null;
            }
            if (validation.WarningCount > 0) Debug.LogWarning("[GameCore Build] " + validation);

            var target = profile.TargetPlatform;
            var group = BuildPipeline.GetBuildTargetGroup(target);
            var named = NamedBuildTarget.FromBuildTargetGroup(group);

            // Remember everything we change.
            string prevDefines = PlayerSettings.GetScriptingDefineSymbols(named);
            var prevBackend = PlayerSettings.GetScriptingBackend(named);
            bool prevAab = EditorUserBuildSettings.buildAppBundle;

            string output = string.IsNullOrEmpty(outputPathOverride) ? null : outputPathOverride;
            try
            {
                PlayerSettings.SetScriptingDefineSymbols(named, string.Join(";", EffectiveDefines(profile)));
                PlayerSettings.SetScriptingBackend(named, profile.ScriptingBackend);
                if (target == BuildTarget.Android) EditorUserBuildSettings.buildAppBundle = profile.BuildAppBundle;
                if (profile.AutoIncrementBundleVersionCode) BumpVersionCode(target);

                output ??= ResolveOutputPath(profile);
                string dir = Path.GetDirectoryName(output);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var options = BuildOptions.None;
                if (profile.DevelopmentBuild) options |= BuildOptions.Development;
                if (profile.DevelopmentBuild && profile.AllowDebugging) options |= BuildOptions.AllowDebugging;

                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = EnabledScenes(),
                    locationPathName = output,
                    target = target,
                    targetGroup = group,
                    options = options
                });

                var s = report.summary;
                if (s.result == BuildResult.Succeeded)
                    Debug.Log($"[GameCore Build] '{profile.ProfileName}' succeeded: {output} ({s.totalSize / (1024f * 1024f):0.0} MB, {s.totalTime.TotalSeconds:0}s)");
                else
                    Debug.LogError($"[GameCore Build] '{profile.ProfileName}' {s.result}: {s.totalErrors} error(s). See the Console / Editor.log.");
                return report;
            }
            finally
            {
                PlayerSettings.SetScriptingDefineSymbols(named, prevDefines);
                PlayerSettings.SetScriptingBackend(named, prevBackend);
                EditorUserBuildSettings.buildAppBundle = prevAab;
                AssetDatabase.SaveAssets(); // keep the bumped version code
            }
        }

        private static void BumpVersionCode(BuildTarget target)
        {
            if (target == BuildTarget.Android) PlayerSettings.Android.bundleVersionCode++;
            else if (target == BuildTarget.iOS && int.TryParse(PlayerSettings.iOS.buildNumber, out int n)) PlayerSettings.iOS.buildNumber = (n + 1).ToString();
        }

        private static string[] EnabledScenes() => EditorBuildSettings.scenes.Where(s => s.enabled && !string.IsNullOrEmpty(s.path)).Select(s => s.path).ToArray();

        private static void EnsureFolder(string folder)
        {
            folder = folder.Replace('\\', '/').TrimEnd('/');
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
#endif
