#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Settings
{
    /// <summary>One ScriptableObject type marked with <see cref="GameCoreSettingsAttribute"/>.</summary>
    public sealed class SettingsTypeInfo
    {
        public Type Type;
        public GameCoreSettingsAttribute Attribute;
        public string Title;
        public int Order;
    }

    /// <summary>One Hub page: every settings type that names the same path.</summary>
    public sealed class SettingsPageInfo
    {
        public string Title;
        public GameCoreDashboardCategory Category;
        public int Order;
        public readonly List<SettingsTypeInfo> Types = new List<SettingsTypeInfo>();

        /// <summary>Stable tab id, e.g. "settings.game.quest".</summary>
        public string Id => "settings." + Category.ToString().ToLowerInvariant() + "." + GameCoreSettingsPages.Slug(Title);
    }

    /// <summary>Turns [GameCoreSettings] types into Hub pages. Pure functions, so the grouping rules can be unit-tested.</summary>
    public static class GameCoreSettingsPages
    {
        private static readonly string[] TitleSuffixes = { "Settings", "Config", "SO" };
        private static Dictionary<string, bool> s_AssemblyInAssets;

        /// <summary>
        /// Splits "Group/Page" into a sidebar group and a page title. Returns true when the first segment named a group;
        /// otherwise the group is Game for types declared under Assets and Packages for types from a package.
        /// </summary>
        public static bool ParsePath(string path, bool declaredInAssets, out GameCoreDashboardCategory category, out string pageTitle)
        {
            category = declaredInAssets ? GameCoreDashboardCategory.Game : GameCoreDashboardCategory.Packages;
            var parts = new List<string>();
            foreach (string part in (path ?? "").Split('/', '\\'))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0) parts.Add(trimmed);
            }

            if (parts.Count == 0)
            {
                pageTitle = "Settings";
                return false;
            }

            if (parts.Count > 1 && TryParseCategory(parts[0], out GameCoreDashboardCategory named))
            {
                category = named;
                pageTitle = string.Join(" / ", parts.GetRange(1, parts.Count - 1));
                return true;
            }

            pageTitle = string.Join(" / ", parts);
            return false;
        }

        public static bool TryParseCategory(string text, out GameCoreDashboardCategory category)
        {
            if (string.Equals(text, "Package", StringComparison.OrdinalIgnoreCase))
            {
                category = GameCoreDashboardCategory.Packages;
                return true;
            }
            return Enum.TryParse(text, true, out category) && Enum.IsDefined(typeof(GameCoreDashboardCategory), category);
        }

        /// <summary>"QuestCardSettings" -> "Quest Card"; the attribute's Title wins when set.</summary>
        public static string MakeCardTitle(Type type, GameCoreSettingsAttribute attribute = null)
        {
            if (attribute != null && !string.IsNullOrWhiteSpace(attribute.Title)) return attribute.Title.Trim();
            string name = type != null ? type.Name : "";
            foreach (string suffix in TitleSuffixes)
            {
                if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal))
                {
                    name = name.Substring(0, name.Length - suffix.Length);
                    break;
                }
            }
            return ObjectNames.NicifyVariableName(name);
        }

        /// <summary>Lower-case id fragment: letters and digits kept, everything else becomes '-'.</summary>
        public static string Slug(string text)
        {
            var sb = new StringBuilder();
            foreach (char c in (text ?? "").ToLowerInvariant())
                sb.Append(char.IsLetterOrDigit(c) ? c : '-');
            return sb.ToString().Trim('-');
        }

        /// <summary>True for a concrete ScriptableObject type, the only kind of type a settings page can show.</summary>
        public static bool IsSupportedType(Type type)
        {
            return type != null && !type.IsAbstract && !type.IsGenericTypeDefinition && typeof(ScriptableObject).IsAssignableFrom(type)
                   && !typeof(UnityEditor.Editor).IsAssignableFrom(type) && !typeof(EditorWindow).IsAssignableFrom(type);
        }

        /// <summary>
        /// Groups the given types into pages (same group + same page title = one page), sorted by group, order, title.
        /// Types that are not concrete ScriptableObjects or have no attribute are skipped.
        /// </summary>
        public static List<SettingsPageInfo> BuildPages(IEnumerable<Type> types, Func<Type, bool> isDeclaredInAssets = null)
        {
            isDeclaredInAssets = isDeclaredInAssets ?? IsDeclaredInAssets;
            var byKey = new Dictionary<string, SettingsPageInfo>(StringComparer.OrdinalIgnoreCase);
            var pages = new List<SettingsPageInfo>();

            foreach (Type type in types)
            {
                if (!IsSupportedType(type)) continue;
                var attribute = (GameCoreSettingsAttribute)Attribute.GetCustomAttribute(type, typeof(GameCoreSettingsAttribute), false);
                if (attribute == null) continue;

                ParsePath(attribute.Path, isDeclaredInAssets(type), out GameCoreDashboardCategory category, out string title);
                string key = category + "/" + title;
                if (!byKey.TryGetValue(key, out SettingsPageInfo page))
                {
                    page = new SettingsPageInfo { Title = title, Category = category, Order = attribute.Order };
                    byKey[key] = page;
                    pages.Add(page);
                }

                page.Order = Math.Min(page.Order, attribute.Order);
                page.Types.Add(new SettingsTypeInfo { Type = type, Attribute = attribute, Title = MakeCardTitle(type, attribute), Order = attribute.Order });
            }

            foreach (SettingsPageInfo page in pages)
            {
                page.Types.Sort((a, b) =>
                {
                    int cmp = a.Order.CompareTo(b.Order);
                    return cmp != 0 ? cmp : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
                });
            }

            pages.Sort((a, b) =>
            {
                int cmp = a.Category.CompareTo(b.Category);
                if (cmp != 0) return cmp;
                cmp = a.Order.CompareTo(b.Order);
                return cmp != 0 ? cmp : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            });
            return pages;
        }

        /// <summary>True when the type's assembly is compiled from scripts under Assets (game code), false for packages.</summary>
        public static bool IsDeclaredInAssets(Type type)
        {
            if (type == null) return false;
            if (s_AssemblyInAssets == null)
            {
                s_AssemblyInAssets = new Dictionary<string, bool>(StringComparer.Ordinal);
                try
                {
                    foreach (UnityEditor.Compilation.Assembly assembly in CompilationPipeline.GetAssemblies(AssembliesType.Editor))
                    {
                        string first = assembly.sourceFiles != null && assembly.sourceFiles.Length > 0 ? assembly.sourceFiles[0] : "";
                        s_AssemblyInAssets[assembly.name] = first.Replace('\\', '/').StartsWith("Assets/", StringComparison.Ordinal);
                    }
                }
                catch (Exception)
                {
                    // Compilation pipeline not ready: fall back to the name check below.
                }
            }

            string name = type.Assembly.GetName().Name;
            if (s_AssemblyInAssets.TryGetValue(name, out bool inAssets)) return inAssets;
            return name.StartsWith("Assembly-CSharp", StringComparison.Ordinal);
        }
    }

    /// <summary>Creates one Hub tab per settings page found in the project.</summary>
    public sealed class GameCoreSettingsTabProvider : IGameCoreDashboardTabProvider
    {
        public IEnumerable<IGameCoreDashboardTab> CreateTabs()
        {
            var types = new List<Type>();
            foreach (Type type in TypeCache.GetTypesWithAttribute<GameCoreSettingsAttribute>())
            {
                // Settings types declared inside test assemblies are fixtures, not project settings.
                if (!IsTestAssembly(type.Assembly)) types.Add(type);
            }

            foreach (SettingsPageInfo page in GameCoreSettingsPages.BuildPages(types))
                yield return new SettingsPageTab(page);
        }

        private static bool IsTestAssembly(System.Reflection.Assembly assembly)
        {
            foreach (System.Reflection.AssemblyName reference in assembly.GetReferencedAssemblies())
                if (reference.Name == "nunit.framework") return true;
            return false;
        }
    }
}
#endif
