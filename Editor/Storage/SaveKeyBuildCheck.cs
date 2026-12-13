using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace GameCore.Editor.Storage
{
    /// <summary>
    /// Warns when a non-development build ships a save passphrase typed into a GameCoreRoot or StorageInstallerBehaviour Inspector.
    /// A serialized passphrase is stored as plain text in the scene/prefab, so anyone can read it from the build.
    /// The build is never blocked: this only logs a warning per offending asset.
    /// </summary>
    public sealed class SaveKeyBuildCheck : IPreprocessBuildWithReport
    {
        private static readonly Regex SerializedKey = new Regex(@"^\s*_encryption(?:Key|Passphrase):[ \t]*(\S.*)$", RegexOptions.Multiline);

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            if ((report.summary.options & BuildOptions.Development) != 0) return;

            foreach (string path in FindAssetsWithSerializedKey(EnabledBuildScenes()))
            {
                Debug.LogWarning(
                    "[GameCore] '" + path + "' has a save encryption key typed into GameCoreRoot or StorageInstallerBehaviour. It is stored as plain text in this release build. " +
                    "Leave the field empty and register an ISaveKeyProvider (or set GameCoreRoot.RuntimeSaveKeyProvider) instead.",
                    AssetDatabase.LoadMainAssetAtPath(path));
            }
        }

        private static IEnumerable<string> EnabledBuildScenes()
        {
            foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
                if (scene.enabled && !string.IsNullOrEmpty(scene.path))
                    yield return scene.path;
        }

        /// <summary>Returns the given scenes, plus every prefab under Assets, whose YAML holds a non-empty <c>_encryptionKey</c> (GameCoreRoot) or <c>_encryptionPassphrase</c> (StorageInstallerBehaviour).</summary>
        public static List<string> FindAssetsWithSerializedKey(IEnumerable<string> scenePaths)
        {
            var hits = new List<string>();
            var candidates = new List<string>(scenePaths);
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" }))
                candidates.Add(AssetDatabase.GUIDToAssetPath(guid));

            foreach (string path in candidates)
            {
                if (HasSerializedKey(path)) hits.Add(path);
            }
            return hits;
        }

        /// <summary>True when the text-serialized asset at <paramref name="path"/> contains a non-empty <c>_encryptionKey</c> value.</summary>
        public static bool HasSerializedKey(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                string text = File.ReadAllText(path);
                return text.IndexOf("_encryption", System.StringComparison.Ordinal) >= 0 && ContainsSerializedKey(text);
            }
            catch (IOException)
            {
                return false;
            }
        }

        /// <summary>True when the YAML text holds <c>_encryptionKey:</c> followed by a value (empty and quoted-empty values do not count).</summary>
        public static bool ContainsSerializedKey(string yaml)
        {
            if (string.IsNullOrEmpty(yaml)) return false;
            foreach (Match m in SerializedKey.Matches(yaml))
            {
                string value = m.Groups[1].Value.Trim();
                if (value.Length > 0 && value != "''" && value != "\"\"") return true;
            }
            return false;
        }
    }
}
