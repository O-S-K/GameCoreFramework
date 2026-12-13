#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard
{
    public enum GameCoreDashboardCategory
    {
        Core = 0,
        Production = 1,
        Security = 2,
        Debug = 3,
        UI = 4,
        Game = 5,
        /// <summary>Settings pages contributed by packages (see GameCoreSettingsAttribute).</summary>
        Packages = 6
    }

    /// <summary>
    /// Contract implemented by any GameCore package or Game Editor script to register a tab
    /// automatically into the unified GameCore Studio Dashboard (discovered via TypeCache).
    /// Zero cross-package coupling required.
    /// </summary>
    public interface IGameCoreDashboardTab
    {
        string Id { get; }
        string Title { get; }
        GameCoreDashboardCategory Category { get; }
        int Order { get; }
        string BadgeText { get; }

        void OnEnable();
        void OnDisable();
        void OnGUI();
        void OnInspectorUpdate();
    }

    /// <summary>
    /// Supplies tabs that cannot be created with a parameterless constructor (one tab per settings page, per asset, ...).
    /// Implement it on a class with a public parameterless constructor; the Hub calls <see cref="CreateTabs"/> on every discovery.
    /// </summary>
    public interface IGameCoreDashboardTabProvider
    {
        IEnumerable<IGameCoreDashboardTab> CreateTabs();
    }

    /// <summary>
    /// Shared lightweight IMGUI styling helpers for consistent look across all Dashboard tabs.
    /// </summary>
    public static class GameCoreDashboardStyles
    {
        private static GUIStyle _cardBox;
        private static GUIStyle _sectionHeader;
        private static GUIStyle _mutedLabel;
        private static GUIStyle _badgeStyle;
        private static GUIStyle _categoryHeader;
        private static GUIStyle _sidebarItem;
        private static GUIStyle _sidebarItemSelected;

        public static GUIStyle CardBox => _cardBox ??= new GUIStyle("HelpBox")
        {
            padding = new RectOffset(12, 12, 10, 10),
            margin = new RectOffset(0, 0, 4, 8)
        };

        public static GUIStyle SectionHeader => _sectionHeader ??= new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 13,
            margin = new RectOffset(0, 0, 2, 6)
        };

        public static GUIStyle MutedLabel => _mutedLabel ??= new GUIStyle(EditorStyles.miniLabel)
        {
            wordWrap = true,
            normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.68f, 0.71f, 0.76f) : new Color(0.35f, 0.38f, 0.42f) }
        };

        public static GUIStyle BadgeStyle => _badgeStyle ??= new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            fontSize = 9,
            padding = new RectOffset(5, 5, 1, 1)
        };

        public static GUIStyle CategoryHeader => _categoryHeader ??= new GUIStyle(EditorStyles.miniBoldLabel)
        {
            fontSize = 10,
            alignment = TextAnchor.LowerLeft,
            padding = new RectOffset(10, 6, 0, 4),
            normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.55f, 0.72f, 0.95f) : new Color(0.15f, 0.35f, 0.65f) }
        };

        public static GUIStyle SidebarItem => _sidebarItem ??= new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleLeft,
            padding = new RectOffset(12, 8, 5, 5),
            margin = new RectOffset(4, 4, 1, 1),
            fixedHeight = 26f
        };

        public static GUIStyle SidebarItemSelected => _sidebarItemSelected ??= new GUIStyle(SidebarItem)
        {
            fontStyle = FontStyle.Bold,
            normal = { textColor = Color.white }
        };

        public static void BeginCard(string title = null, string subtitle = null)
        {
            EditorGUILayout.BeginVertical(CardBox);
            if (!string.IsNullOrEmpty(title))
                EditorGUILayout.LabelField(title, SectionHeader);
            if (!string.IsNullOrEmpty(subtitle))
            {
                EditorGUILayout.LabelField(subtitle, MutedLabel);
                EditorGUILayout.Space(4f);
            }
        }

        public static void EndCard()
        {
            EditorGUILayout.EndVertical();
        }

        public static void DrawStatusPill(string text, Color bg)
        {
            if (string.IsNullOrEmpty(text)) return;
            var content = new GUIContent(text);
            Vector2 size = BadgeStyle.CalcSize(content);
            Rect rect = GUILayoutUtility.GetRect(size.x + 6f, 16f, GUILayout.ExpandWidth(false));
            rect.y += 1f;
            EditorGUI.DrawRect(rect, bg);
            var prev = GUI.contentColor;
            GUI.contentColor = Color.white;
            GUI.Label(rect, content, BadgeStyle);
            GUI.contentColor = prev;
        }

        public static Color GetBadgeColor(string badge)
        {
            if (string.IsNullOrEmpty(badge)) return new Color(0.32f, 0.35f, 0.40f);
            string upper = badge.ToUpperInvariant();
            if (upper.Contains("ERR") || upper.Contains("FAIL") || upper.Contains("RISK"))
                return new Color(0.75f, 0.22f, 0.22f);
            if (upper.Contains("WARN") || upper.Contains("DEV") || upper.Contains("OFF"))
                return new Color(0.76f, 0.50f, 0.12f);
            if (upper.Contains("LIVE") || upper.Contains("PRO") || upper.Contains("GAME"))
                return new Color(0.18f, 0.48f, 0.78f);
            return new Color(0.18f, 0.56f, 0.34f);
        }
    }
}
#endif
