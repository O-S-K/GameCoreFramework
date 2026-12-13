#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Build
{
    /// <summary>Which release lane a build profile is for. Ordered: the Hub lists Dev, Staging, Prod.</summary>
    public enum BuildEnvironmentKind
    {
        Dev = 0,
        Staging = 1,
        Prod = 2
    }

    /// <summary>
    /// Declarative build preset: target, scripting backend, defines to add/remove/forbid, output naming and release
    /// guards. Built by <see cref="GameCoreBuildRunner"/> (Hub "Build &amp; Release" tab) or from CI through
    /// <see cref="GameCoreBuildCLI.BuildFromCommandLine"/>. Player settings it changes are restored after the build,
    /// except the bumped version code.
    /// </summary>
    [CreateAssetMenu(fileName = "BuildProfile", menuName = "GameCore/Build Profile", order = 40)]
    public sealed class GameCoreBuildProfileSO : ScriptableObject
    {
        [Tooltip("Name used in file names and by the CLI (-profile <name>).")]
        public string ProfileName = "Dev";
        public BuildEnvironmentKind Environment = BuildEnvironmentKind.Dev;
        public BuildTarget TargetPlatform = BuildTarget.Android;
        public ScriptingImplementation ScriptingBackend = ScriptingImplementation.Mono2x;
        [Tooltip("Android: build an .aab (Google Play) instead of an .apk.")]
        public bool BuildAppBundle;
        public bool DevelopmentBuild = true;
        [Tooltip("Script debugging (needs DevelopmentBuild).")]
        public bool AllowDebugging = true;
        [Tooltip("Android bundleVersionCode / iOS build number +1 for every build of this profile.")]
        public bool AutoIncrementBundleVersionCode;

        [Header("Scripting defines (applied for the build only)")]
        public string[] DefinesToAdd = { "GAMECORE_DEBUG" };
        public string[] DefinesToRemove = new string[0];
        [Tooltip("Validation fails if any of these is still active once DefinesToAdd/Remove are applied.")]
        public string[] ForbiddenDefines = new string[0];

        [Header("Output")]
        public string OutputDirectory = "Builds";
        [Tooltip("Tokens: {product} {profile} {version} {code} {platform} {date} {ext}.")]
        public string OutputFileNamePattern = "{product}_{profile}_v{version}.{ext}";

        [Header("Release guards")]
        [Tooltip("Prod Android builds must use a custom keystore (never the debug key).")]
        public bool RequireCustomKeystoreOnProd;
        [Tooltip("Run GameCore Security's pre-build audit when com.gamecore.security is installed; its errors block the build.")]
        public bool RunSecurityAuditIfInstalled;

        /// <summary>Fills <paramref name="profile"/> with the recommended values for <paramref name="environment"/>.</summary>
        public static void ApplyPreset(GameCoreBuildProfileSO profile, BuildEnvironmentKind environment)
        {
            if (profile == null) return;
            profile.ProfileName = environment.ToString();
            profile.Environment = environment;
            profile.TargetPlatform = EditorUserBuildSettings.activeBuildTarget;
            profile.OutputDirectory = "Builds";
            profile.OutputFileNamePattern = "{product}_{profile}_v{version}.{ext}";

            switch (environment)
            {
                case BuildEnvironmentKind.Dev:
                    profile.ScriptingBackend = ScriptingImplementation.Mono2x; // fast iteration
                    profile.BuildAppBundle = false;
                    profile.DevelopmentBuild = true;
                    profile.AllowDebugging = true;
                    profile.AutoIncrementBundleVersionCode = false;
                    profile.DefinesToAdd = new[] { "GAMECORE_DEBUG" };
                    profile.DefinesToRemove = new string[0];
                    profile.ForbiddenDefines = new string[0];
                    profile.RequireCustomKeystoreOnProd = false;
                    profile.RunSecurityAuditIfInstalled = false;
                    break;

                case BuildEnvironmentKind.Staging:
                    profile.ScriptingBackend = ScriptingImplementation.IL2CPP; // same code path as Prod, QA tools kept
                    profile.BuildAppBundle = false;
                    profile.DevelopmentBuild = false;
                    profile.AllowDebugging = false;
                    profile.AutoIncrementBundleVersionCode = true;
                    profile.DefinesToAdd = new[] { "GAMECORE_DEBUG" };
                    profile.DefinesToRemove = new string[0];
                    profile.ForbiddenDefines = new string[0];
                    profile.RequireCustomKeystoreOnProd = false;
                    profile.RunSecurityAuditIfInstalled = true;
                    break;

                default: // Prod
                    profile.ScriptingBackend = ScriptingImplementation.IL2CPP;
                    profile.BuildAppBundle = true;
                    profile.DevelopmentBuild = false;
                    profile.AllowDebugging = false;
                    profile.AutoIncrementBundleVersionCode = true;
                    profile.DefinesToAdd = new string[0];
                    profile.DefinesToRemove = new[] { "GAMECORE_DEBUG" };
                    profile.ForbiddenDefines = new[] { "GAMECORE_DEBUG" };
                    profile.RequireCustomKeystoreOnProd = true;
                    profile.RunSecurityAuditIfInstalled = true;
                    break;
            }
        }

        private void Reset() => ApplyPreset(this, BuildEnvironmentKind.Dev);
    }
}
#endif
