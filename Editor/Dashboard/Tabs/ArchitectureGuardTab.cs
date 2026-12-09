#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// Live C# Architecture &amp; Dependency Guard tab inside GameCore Studio Hub.
    /// Mirrors tools/depgraph.py rules right inside the Unity Editor (0 external process required):
    /// checks L0->L4 layer rules, L2 cross-package isolation, circular dependencies, and stray MonoBehaviour.Update().
    /// </summary>
    public sealed class ArchitectureGuardTab : IGameCoreDashboardTab
    {
        [Serializable]
        private sealed class AsmdefJson
        {
            public string name;
            public string[] references;
            public string[] includePlatforms;
            public string[] defineConstraints;
        }

        private sealed class AsmInfo
        {
            public string Name;
            public string Path;
            public int Layer;
            public string LayerName;
            public bool IsEditor;
            public List<string> References = new List<string>();
        }

        private readonly struct Finding
        {
            public readonly bool IsError;
            public readonly string Code;
            public readonly string Message;
            public readonly string AssetPath;

            public Finding(bool isError, string code, string message, string assetPath = null)
            {
                IsError = isError;
                Code = code;
                Message = message;
                AssetPath = assetPath;
            }
        }

        private static readonly Dictionary<string, int> ExplicitLayers = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["GameCore.Core"] = 0,
            ["GameCore.Core.Burst"] = 0,
            ["GameCore.Modules"] = 1,
            ["GameCore.UI.DOTween"] = 1,
            ["GameCore.Security"] = 2,
            ["GameCore.Debug"] = 2,
            ["GameCore.UIAnimation"] = 2
        };

        private static readonly HashSet<string> UpdateAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TickRunner.cs",
            "UpdateManagerHub.cs",
            "UIAnimationRunner.cs",
            "UIRoot.cs",
            "DebugOverlayBehaviour.cs",
            "DebugConsoleTab.cs",
            "DebugUIFactory.cs",
            "DebugObjectPicker.cs",
            "DebugWindowControls.cs",
            "AppBootstrapper.cs",
            "UpdateManagerBenchmark.cs",
            "FpsPlayerController.cs"
        };

        private static readonly Regex UpdateMethodRegex = new Regex(
            @"^\s*(?:private|protected|public|internal)?\s*void\s+(Update|FixedUpdate|LateUpdate)\s*\(\s*\)",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private readonly Dictionary<string, AsmInfo> _assemblies = new Dictionary<string, AsmInfo>(StringComparer.Ordinal);
        private readonly List<Finding> _findings = new List<Finding>();
        private int _errorCount;
        private int _warningCount;

        public string Id => "core.archguard";
        public string Title => "Architecture Guard";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 10;

        public string BadgeText
        {
            get
            {
                if (_errorCount > 0) return $"{_errorCount} ERR";
                if (_warningCount > 0) return $"{_warningCount} WARN";
                return _assemblies.Count > 0 ? "PASS" : "SCAN";
            }
        }

        public void OnEnable()
        {
            RunScan();
        }

        public void OnDisable() { }
        public void OnInspectorUpdate() { }

        public void OnGUI()
        {
            GameCoreDashboardStyles.BeginCard(
                "Layered Architecture & Dependency Guard (L0 → L4)",
                "Verifies downward-only assembly layers, L2 package decoupling, zero circular dependencies, and UpdateManager hygiene.");

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Run Architecture Scan", GUILayout.Height(26f)))
                RunScan();
            if (GUILayout.Button("Export Docs/DEPENDENCY_GRAPH.md", GUILayout.Height(26f)))
                ExportMarkdown("Docs/DEPENDENCY_GRAPH.md");
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(6f);
            EditorGUILayout.BeginHorizontal();
            GameCoreDashboardStyles.DrawStatusPill($"Assemblies: {_assemblies.Count}", new Color(0.24f, 0.34f, 0.48f));
            GUILayout.Space(6f);
            GameCoreDashboardStyles.DrawStatusPill($"Errors: {_errorCount}",
                _errorCount > 0 ? new Color(0.75f, 0.22f, 0.22f) : new Color(0.18f, 0.56f, 0.34f));
            GUILayout.Space(6f);
            GameCoreDashboardStyles.DrawStatusPill($"Warnings: {_warningCount}",
                _warningCount > 0 ? new Color(0.76f, 0.50f, 0.12f) : new Color(0.22f, 0.44f, 0.58f));
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            GameCoreDashboardStyles.EndCard();

            GameCoreDashboardStyles.BeginCard("Audit Findings", null);
            if (_findings.Count == 0)
            {
                EditorGUILayout.HelpBox("All architecture checks PASSED with 0 errors and 0 warnings!", MessageType.Info);
            }
            else
            {
                for (int i = 0; i < _findings.Count; i++)
                {
                    var f = _findings[i];
                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.HelpBox($"[{f.Code}] {f.Message}", f.IsError ? MessageType.Error : MessageType.Warning);
                    if (!string.IsNullOrEmpty(f.AssetPath) && GUILayout.Button("Ping", GUILayout.Width(48f), GUILayout.Height(36f)))
                    {
                        var obj = AssetDatabase.LoadMainAssetAtPath(f.AssetPath);
                        if (obj != null) EditorGUIUtility.PingObject(obj);
                    }
                    EditorGUILayout.EndHorizontal();
                }
            }
            GameCoreDashboardStyles.EndCard();

            GameCoreDashboardStyles.BeginCard("Assembly Layer Matrix", null);
            foreach (var asm in _assemblies.Values.OrderBy(a => a.Layer).ThenBy(a => a.Name, StringComparer.Ordinal))
            {
                var internalRefs = asm.References.Where(r => _assemblies.ContainsKey(r)).ToArray();
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(asm.LayerName, GameCoreDashboardStyles.MutedLabel, GUILayout.Width(135f));
                EditorGUILayout.LabelField(asm.Name, EditorStyles.boldLabel, GUILayout.Width(215f));
                EditorGUILayout.LabelField(internalRefs.Length > 0 ? "→ " + string.Join(", ", internalRefs) : "(base)", GameCoreDashboardStyles.MutedLabel);
                EditorGUILayout.EndHorizontal();
            }
            GameCoreDashboardStyles.EndCard();
        }

        public void RunScan()
        {
            _assemblies.Clear();
            _findings.Clear();
            _errorCount = 0;
            _warningCount = 0;

            string[] guids = AssetDatabase.FindAssets("t:AssemblyDefinitionAsset");
            foreach (string guid in guids)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guid);
                if (!assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) &&
                    !assetPath.StartsWith("Packages/com.gamecore.", StringComparison.OrdinalIgnoreCase))
                    continue;

                string fullPath = Path.GetFullPath(assetPath);
                if (!File.Exists(fullPath)) continue;

                try
                {
                    var data = JsonUtility.FromJson<AsmdefJson>(File.ReadAllText(fullPath, Encoding.UTF8));
                    if (data == null || string.IsNullOrEmpty(data.name)) continue;

                    int layer = ClassifyLayer(data);
                    var info = new AsmInfo
                    {
                        Name = data.name,
                        Path = assetPath,
                        Layer = layer,
                        LayerName = GetLayerName(layer),
                        IsEditor = data.includePlatforms != null && data.includePlatforms.Length == 1 && data.includePlatforms[0] == "Editor"
                    };

                    if (data.references != null)
                    {
                        foreach (string r in data.references)
                        {
                            if (!string.IsNullOrEmpty(r) && !r.StartsWith("GUID:", StringComparison.Ordinal))
                                info.References.Add(r);
                        }
                    }

                    _assemblies[info.Name] = info;
                }
                catch { }
            }

            CheckCycles();
            CheckLayerRules();
            CheckStrayUpdates();

            _errorCount = _findings.Count(f => f.IsError);
            _warningCount = _findings.Count(f => !f.IsError);
        }

        private void CheckCycles()
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var inStack = new HashSet<string>(StringComparer.Ordinal);
            var stack = new List<string>();

            void Dfs(string node)
            {
                visited.Add(node);
                inStack.Add(node);
                stack.Add(node);
                foreach (string r in _assemblies[node].References)
                {
                    if (!_assemblies.ContainsKey(r)) continue;
                    if (!visited.Contains(r)) Dfs(r);
                    else if (inStack.Contains(r))
                    {
                        int idx = stack.IndexOf(r);
                        var cyc = stack.Skip(idx).Concat(new[] { r });
                        _findings.Add(new Finding(true, "ARCH001", $"Circular dependency: {string.Join(" -> ", cyc)}", _assemblies[node].Path));
                    }
                }
                stack.RemoveAt(stack.Count - 1);
                inStack.Remove(node);
            }

            foreach (string name in _assemblies.Keys.OrderBy(k => k, StringComparer.Ordinal))
                if (!visited.Contains(name)) Dfs(name);
        }

        private void CheckLayerRules()
        {
            foreach (var src in _assemblies.Values)
            {
                if (src.Layer == 99) continue;
                foreach (string r in src.References)
                {
                    if (!_assemblies.TryGetValue(r, out var tgt)) continue;
                    if (tgt.Layer == 99)
                    {
                        _findings.Add(new Finding(true, "ARCH002", $"Non-test '{src.Name}' references test '{tgt.Name}'.", src.Path));
                        continue;
                    }
                    if (!src.IsEditor && tgt.IsEditor)
                    {
                        _findings.Add(new Finding(true, "ARCH003", $"Runtime '{src.Name}' references Editor '{tgt.Name}'.", src.Path));
                        continue;
                    }
                    if (src.Layer == 2 && tgt.Layer == 2 && src.Name != tgt.Name)
                    {
                        _findings.Add(new Finding(true, "ARCH004", $"L2 package '{src.Name}' cannot depend on sibling L2 '{tgt.Name}'.", src.Path));
                        continue;
                    }
                    if (src.Layer < 3 && tgt.Layer > src.Layer)
                    {
                        _findings.Add(new Finding(true, "ARCH005", $"Upward dependency: '{src.Name}' ({src.LayerName}) -> '{tgt.Name}' ({tgt.LayerName}).", src.Path));
                    }
                }
            }
        }

        private void CheckStrayUpdates()
        {
            string[] scriptGuids = AssetDatabase.FindAssets("t:MonoScript", new[] { "Assets" });
            foreach (string guid in scriptGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.IndexOf("/Editor/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    path.IndexOf("/Tests/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    path.IndexOf("/PlayModeTests/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    path.IndexOf("/Benchmarks/", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                string fileName = Path.GetFileName(path);
                if (UpdateAllowlist.Contains(fileName)) continue;

                string full = Path.GetFullPath(path);
                if (!File.Exists(full)) continue;

                string text = File.ReadAllText(full, Encoding.UTF8);
                if (!text.Contains("MonoBehaviour") && !text.Contains("UIViewBase")) continue;

                var match = UpdateMethodRegex.Match(text);
                if (match.Success)
                {
                    _findings.Add(new Finding(
                        false,
                        "PERF001",
                        $"Stray '{match.Groups[1].Value}()' in {path}. Prefer ManagedBehaviour / ITickable / JobTransformBehaviour.",
                        path));
                }
            }
        }

        private void ExportMarkdown(string relativePath)
        {
            RunScan();
            var sb = new StringBuilder(1024);
            sb.AppendLine("# GameCore Dependency Graph");
            sb.AppendLine();
            sb.AppendLine($"> Auto-generated by GameCore Architecture Guard ({DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC).");
            sb.AppendLine();
            sb.AppendLine("```mermaid");
            sb.AppendLine("flowchart TD");
            foreach (var asm in _assemblies.Values.Where(a => a.Layer != 99).OrderBy(a => a.Layer).ThenBy(a => a.Name))
            {
                string srcId = asm.Name.Replace(".", "_");
                foreach (string r in asm.References)
                {
                    if (_assemblies.TryGetValue(r, out var tgt) && tgt.Layer != 99)
                        sb.AppendLine($"    {srcId}[\"{asm.Name}\"] --> {tgt.Name.Replace(".", "_")}");
                }
            }
            sb.AppendLine("```");

            string full = Path.GetFullPath(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, sb.ToString(), new UTF8Encoding(false));
            Debug.Log($"[GameCore Architecture Guard] Exported dependency graph to {full}");
        }

        private static int ClassifyLayer(AsmdefJson data)
        {
            if (ExplicitLayers.TryGetValue(data.name, out int explicitLayer))
                return explicitLayer;
            if ((data.defineConstraints != null && data.defineConstraints.Contains("UNITY_INCLUDE_TESTS")) ||
                data.name.Contains(".Tests.") || data.name.EndsWith("Tests") || data.name.Contains("PlayModeTests"))
                return 99;
            if ((data.includePlatforms != null && data.includePlatforms.Length == 1 && data.includePlatforms[0] == "Editor") ||
                data.name.EndsWith(".Editor"))
                return 3;
            return 4;
        }

        private static string GetLayerName(int layer)
        {
            switch (layer)
            {
                case 0: return "L0_Kernel";
                case 1: return "L1_FrameworkModules";
                case 2: return "L2_DomainPackages";
                case 3: return "L3_EditorTooling";
                case 4: return "L4_GameAssemblies";
                default: return "Tests";
            }
        }
    }
}
#endif
