#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using GameCore.Pooling;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace GameCore.Editor.Performance
{
    public enum PerfAuditSeverity : byte
    {
        Info = 0,
        Warning = 1,
        Critical = 2
    }

    public sealed class PerfAuditIssue
    {
        public PerfAuditSeverity Severity;
        public string Category;
        public string AssetPath;
        public string Message;
        public bool CanAutoFix;
    }

    public sealed class PerfAuditReport
    {
        public int MaterialsScanned;
        public int PrefabsScanned;
        public int PoolCatalogsScanned;
        public readonly List<PerfAuditIssue> Issues = new(32);

        public int WarningCount
        {
            get
            {
                int c = 0;
                for (int i = 0; i < Issues.Count; i++)
                    if (Issues[i].Severity == PerfAuditSeverity.Warning) c++;
                return c;
            }
        }

        public int CriticalCount
        {
            get
            {
                int c = 0;
                for (int i = 0; i < Issues.Count; i++)
                    if (Issues[i].Severity == PerfAuditSeverity.Critical) c++;
                return c;
            }
        }

        public int AutoFixableCount
        {
            get
            {
                int c = 0;
                for (int i = 0; i < Issues.Count; i++)
                    if (Issues[i].CanAutoFix) c++;
                return c;
            }
        }
    }

    /// <summary>
    /// Static Editor performance auditor for GameCore projects.
    /// Catches classic mobile/horde FPS killers (GPU Instancing disabled, UI Outline 5x vertex bloat,
    /// PoolCatalogSO cap mismatches, ShadowCasting on high-count pooled prefabs) and offers safe 1-click Auto-Fix.
    /// </summary>
    public static class ProjectPerformanceAuditor
    {
        public static PerfAuditReport RunAudit(string searchFolder = "Assets")
        {
            var report = new PerfAuditReport();
            string[] roots = { string.IsNullOrEmpty(searchFolder) ? "Assets" : searchFolder };

            AuditMaterials(roots, report);
            AuditUiPrefabs(roots, report);
            AuditPoolCatalogs(roots, report);

            return report;
        }

        /// <summary>Enables GPU Instancing on all non-instanced project materials and fixes PoolCatalogSO cap mismatches.</summary>
        public static int AutoFixSafeIssues(string searchFolder = "Assets")
        {
            string[] roots = { string.IsNullOrEmpty(searchFolder) ? "Assets" : searchFolder };
            int fixedCount = 0;

            string[] matGuids = AssetDatabase.FindAssets("t:Material", roots);
            for (int i = 0; i < matGuids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(matGuids[i]);
                var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (mat == null || mat.enableInstancing || !SupportsInstancingAudit(mat)) continue;

                mat.enableInstancing = true;
                EditorUtility.SetDirty(mat);
                fixedCount++;
            }

            string[] catGuids = AssetDatabase.FindAssets("t:PoolCatalogSO", roots);
            for (int i = 0; i < catGuids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(catGuids[i]);
                var cat = AssetDatabase.LoadAssetAtPath<PoolCatalogSO>(path);
                if (cat == null || cat.Entries == null) continue;

                bool dirty = false;
                for (int j = 0; j < cat.Entries.Count; j++)
                {
                    var e = cat.Entries[j];
                    if (e != null && e.MaxSize > 0 && e.MaxSize < e.PrewarmCount)
                    {
                        e.MaxSize = e.PrewarmCount;
                        dirty = true;
                        fixedCount++;
                    }
                }
                if (dirty) EditorUtility.SetDirty(cat);
            }

            if (fixedCount > 0) AssetDatabase.SaveAssets();
            return fixedCount;
        }

        private static void AuditMaterials(string[] roots, PerfAuditReport report)
        {
            string[] guids = AssetDatabase.FindAssets("t:Material", roots);
            report.MaterialsScanned = guids.Length;

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (mat == null || !SupportsInstancingAudit(mat)) continue;

                if (!mat.enableInstancing)
                {
                    report.Issues.Add(new PerfAuditIssue
                    {
                        Severity = PerfAuditSeverity.Warning,
                        Category = "GPU Instancing",
                        AssetPath = path,
                        Message = $"Material '{mat.name}' ({mat.shader.name}) has GPU Instancing OFF -> splits Draw Calls when spawned in quantity.",
                        CanAutoFix = true
                    });
                }
            }
        }

        private static void AuditUiPrefabs(string[] roots, PerfAuditReport report)
        {
            string[] guids = AssetDatabase.FindAssets("t:Prefab", roots);
            report.PrefabsScanned = guids.Length;

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null) continue;

                var outlines = prefab.GetComponentsInChildren<Outline>(includeInactive: true);
                if (outlines != null && outlines.Length > 0)
                {
                    report.Issues.Add(new PerfAuditIssue
                    {
                        Severity = PerfAuditSeverity.Warning,
                        Category = "UI Vertex Bloat",
                        AssetPath = path,
                        Message = $"Prefab '{prefab.name}' uses {outlines.Length} UI Outline component(s) (5x mesh vertices). Prefer Shadow (2x) or TMP Outline.",
                        CanAutoFix = false
                    });
                }
            }
        }

        private static void AuditPoolCatalogs(string[] roots, PerfAuditReport report)
        {
            string[] guids = AssetDatabase.FindAssets("t:PoolCatalogSO", roots);
            report.PoolCatalogsScanned = guids.Length;

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var cat = AssetDatabase.LoadAssetAtPath<PoolCatalogSO>(path);
                if (cat == null || cat.Entries == null) continue;

                for (int j = 0; j < cat.Entries.Count; j++)
                {
                    var e = cat.Entries[j];
                    if (e == null) continue;

                    if (e.MaxSize > 0 && e.MaxSize < e.PrewarmCount)
                    {
                        report.Issues.Add(new PerfAuditIssue
                        {
                            Severity = PerfAuditSeverity.Critical,
                            Category = "Pool Catalog",
                            AssetPath = path,
                            Message = $"Entry '{e.Group}' has MaxSize ({e.MaxSize}) < PrewarmCount ({e.PrewarmCount}).",
                            CanAutoFix = true
                        });
                    }

                    if (e.Prefab != null && e.MaxSize >= 50)
                    {
                        var renderers = e.Prefab.GetComponentsInChildren<Renderer>(includeInactive: true);
                        for (int r = 0; r < renderers.Length; r++)
                        {
                            if (renderers[r].shadowCastingMode != ShadowCastingMode.Off)
                            {
                                report.Issues.Add(new PerfAuditIssue
                                {
                                    Severity = PerfAuditSeverity.Info,
                                    Category = "Horde Shadows",
                                    AssetPath = AssetDatabase.GetAssetPath(e.Prefab),
                                    Message = $"High-count pooled prefab '{e.Prefab.name}' (MaxSize={e.MaxSize}) casts shadows on '{renderers[r].name}'. Disabling ShadowCasting cuts Draw Calls in half.",
                                    CanAutoFix = false
                                });
                                break;
                            }
                        }
                    }
                }
            }
        }

        private static bool SupportsInstancingAudit(Material mat)
        {
            if (mat.shader == null) return false;
            string name = mat.shader.name;
            if (string.IsNullOrEmpty(name)) return false;
            // Skip UI / Particle / Skybox / Hidden shaders where instancing is irrelevant or unsupported
            if (name.StartsWith("UI/", StringComparison.Ordinal) ||
                name.StartsWith("Sprites/", StringComparison.Ordinal) ||
                name.StartsWith("Skybox/", StringComparison.Ordinal) ||
                name.StartsWith("Hidden/", StringComparison.Ordinal) ||
                name.StartsWith("Particles/", StringComparison.Ordinal) ||
                name.StartsWith("Legacy Shaders/Particles", StringComparison.Ordinal))
            {
                return false;
            }
            return true;
        }
    }
}
#endif
