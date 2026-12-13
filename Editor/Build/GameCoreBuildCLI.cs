#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace GameCore.Editor.Build
{
    /// <summary>
    /// Headless builds for CI (Jenkins, GitHub Actions...):
    /// <code>Unity -quit -batchmode -projectPath . -executeMethod GameCore.Editor.Build.GameCoreBuildCLI.BuildFromCommandLine -profile Prod [-output Builds/game.aab] [-validateOnly]</code>
    /// Exit codes: 0 success, 1 build failed, 2 validation failed, 3 bad arguments / profile not found.
    /// </summary>
    public static class GameCoreBuildCLI
    {
        public static void BuildFromCommandLine()
        {
            string profileName = Arg("-profile");
            string output = Arg("-output");
            bool validateOnly = HasArg("-validateOnly");

            var profile = GameCoreBuildRunner.FindProfile(profileName);
            if (profile == null)
            {
                Debug.LogError($"[GameCore Build] Profile '{profileName}' not found. Profiles: {string.Join(", ", GameCoreBuildRunner.FindProfiles().ConvertAll(p => p.ProfileName))}");
                Exit(3);
                return;
            }

            var validation = GameCoreBuildRunner.ValidateProfile(profile);
            Debug.Log("[GameCore Build] " + validation);
            if (!validation.CanBuild) { Exit(2); return; }
            if (validateOnly) { Exit(0); return; }

            var report = GameCoreBuildRunner.Build(profile, output);
            Exit(report != null && report.summary.result == BuildResult.Succeeded ? 0 : 1);
        }

        private static string Arg(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }

        private static bool HasArg(string name)
        {
            foreach (var a in Environment.GetCommandLineArgs())
                if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void Exit(int code)
        {
            if (Application.isBatchMode) EditorApplication.Exit(code);
        }
    }
}
#endif
