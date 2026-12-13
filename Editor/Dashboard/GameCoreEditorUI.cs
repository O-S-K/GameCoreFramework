#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard
{
    /// <summary>
    /// A Hub tab that lays itself out to fill the whole content pane (lists that stretch, split views).
    /// The Hub does not wrap such a tab in its own scroll view, so the tab's inner scroll views get a real height.
    /// </summary>
    public interface IGameCoreFillTab { }

    /// <summary>State of a resizable two-pane split (list on the left, detail on the right).</summary>
    [Serializable]
    public sealed class SplitState
    {
        public float LeftWidth;
        public float MinLeft = 180f;
        public float MinRight = 260f;
        [NonSerialized] public bool Dragging;

        public SplitState(float leftWidth) => LeftWidth = leftWidth;
    }

    /// <summary>Shared IMGUI building blocks for the module tools: rows, column headers, toolbars, split views, status bars.</summary>
    public static class GameCoreEditorUI
    {
        public const float RowHeight = 22f;

        /// <summary>Width of the pane the current tab is drawn in. Set by the host (Hub or tool window) before OnGUI.</summary>
        public static float PaneWidth = 600f;

        /// <summary>Repaints the window hosting the current tab. Set by the host before OnGUI.</summary>
        public static Action RepaintHost;

        public static void Repaint() => RepaintHost?.Invoke();

        private static GUIStyle _rowLabel;
        private static GUIStyle _rowLabelMuted;
        private static GUIStyle _rowLabelRight;
        private static GUIStyle _headerLabel;
        private static GUIStyle _emptyState;
        private static GUIStyle _statusBar;
        private static GUIStyle _title;
        private static GUIStyle _codeArea;
        private static GUIStyle _wrapMini;

        public static Color Accent => EditorGUIUtility.isProSkin ? new Color(0.24f, 0.49f, 0.91f) : new Color(0.23f, 0.45f, 0.82f);
        public static Color RowSelected => EditorGUIUtility.isProSkin ? new Color(0.17f, 0.36f, 0.53f) : new Color(0.23f, 0.45f, 0.69f, 0.55f);
        public static Color RowHover => EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.05f) : new Color(0f, 0f, 0f, 0.05f);
        public static Color RowZebra => EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.025f) : new Color(0f, 0f, 0f, 0.03f);
        public static Color Line => EditorGUIUtility.isProSkin ? new Color(0.13f, 0.13f, 0.13f) : new Color(0.62f, 0.62f, 0.62f);
        public static Color PanelBg => EditorGUIUtility.isProSkin ? new Color(0.19f, 0.19f, 0.19f) : new Color(0.80f, 0.80f, 0.80f);
        public static Color Good => new Color(0.20f, 0.62f, 0.36f);
        public static Color Warn => new Color(0.84f, 0.56f, 0.12f);
        public static Color Bad => new Color(0.80f, 0.26f, 0.24f);
        public static Color Neutral => new Color(0.36f, 0.39f, 0.44f);

        public static GUIStyle RowLabel => _rowLabel ??= new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleLeft,
            clipping = TextClipping.Clip,
            wordWrap = false,
            padding = new RectOffset(4, 4, 0, 0)
        };

        public static GUIStyle RowLabelMuted => _rowLabelMuted ??= new GUIStyle(RowLabel)
        {
            fontSize = 11,
            normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.66f, 0.69f, 0.74f) : new Color(0.36f, 0.38f, 0.42f) }
        };

        public static GUIStyle RowLabelRight => _rowLabelRight ??= new GUIStyle(RowLabelMuted) { alignment = TextAnchor.MiddleRight };

        public static GUIStyle HeaderLabel => _headerLabel ??= new GUIStyle(EditorStyles.miniBoldLabel)
        {
            alignment = TextAnchor.MiddleLeft,
            clipping = TextClipping.Clip,
            padding = new RectOffset(4, 4, 0, 0)
        };

        public static GUIStyle EmptyState => _emptyState ??= new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true,
            fontSize = 12,
            padding = new RectOffset(24, 24, 24, 24),
            normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.62f, 0.65f, 0.70f) : new Color(0.38f, 0.40f, 0.44f) }
        };

        public static GUIStyle StatusBarLabel => _statusBar ??= new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.MiddleLeft,
            clipping = TextClipping.Clip,
            padding = new RectOffset(6, 6, 0, 0)
        };

        public static GUIStyle Title => _title ??= new GUIStyle(EditorStyles.boldLabel) { fontSize = 13, clipping = TextClipping.Clip };

        public static GUIStyle WrapMini => _wrapMini ??= new GUIStyle(EditorStyles.miniLabel)
        {
            wordWrap = true,
            normal = { textColor = EditorGUIUtility.isProSkin ? new Color(0.66f, 0.69f, 0.74f) : new Color(0.36f, 0.38f, 0.42f) }
        };

        /// <summary>Monospace, non-wrapping text area for JSON and other file content.</summary>
        public static GUIStyle CodeArea
        {
            get
            {
                if (_codeArea != null) return _codeArea;
                _codeArea = new GUIStyle(EditorStyles.textArea) { wordWrap = false, richText = false, fontSize = 12, padding = new RectOffset(6, 6, 6, 6) };
                Font mono = EditorGUIUtility.Load("Fonts/RobotoMono/RobotoMono-Regular.ttf") as Font;
                if (mono == null) mono = Font.CreateDynamicFontFromOSFont(new[] { "Consolas", "Menlo", "DejaVu Sans Mono", "Courier New" }, 12);
                if (mono != null) _codeArea.font = mono;
                return _codeArea;
            }
        }

        public static GUIContent Icon(string name, string tooltip = null)
        {
            GUIContent found = EditorGUIUtility.IconContent(name);
            return new GUIContent(found != null ? found.image : null, tooltip);
        }

        public static GUIContent IconText(string iconName, string text, string tooltip = null)
        {
            GUIContent found = EditorGUIUtility.IconContent(iconName);
            return new GUIContent(" " + text, found != null ? found.image : null, tooltip);
        }

        // ---------------------------------------------------------------- toolbar

        public static void BeginToolbar() => EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
        public static void EndToolbar() => EditorGUILayout.EndHorizontal();

        public static bool ToolbarButton(string text, float width = 0f, string tooltip = null)
        {
            var content = new GUIContent(text, tooltip);
            return width > 0f
                ? GUILayout.Button(content, EditorStyles.toolbarButton, GUILayout.Width(width))
                : GUILayout.Button(content, EditorStyles.toolbarButton, GUILayout.ExpandWidth(false));
        }

        public static bool ToolbarToggle(bool value, string text, float width = 0f, string tooltip = null)
        {
            var content = new GUIContent(text, tooltip);
            return width > 0f
                ? GUILayout.Toggle(value, content, EditorStyles.toolbarButton, GUILayout.Width(width))
                : GUILayout.Toggle(value, content, EditorStyles.toolbarButton, GUILayout.ExpandWidth(false));
        }

        /// <summary>Toolbar search box with a clear button. Returns the new text.</summary>
        public static string SearchField(string text, float minWidth = 120f)
        {
            text = GUILayout.TextField(text ?? "", EditorStyles.toolbarSearchField, GUILayout.MinWidth(minWidth));
            if (!string.IsNullOrEmpty(text))
            {
                if (GUILayout.Button("×", EditorStyles.toolbarButton, GUILayout.Width(20f)))
                {
                    text = "";
                    GUI.FocusControl(null);
                }
            }
            return text;
        }

        public static bool Matches(string haystack, string search)
        {
            return string.IsNullOrEmpty(search) || (haystack ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ---------------------------------------------------------------- rows

        /// <summary>Reserves one list row and paints its background. Returns the row rect; <paramref name="clicked"/> is true on mouse down inside it.</summary>
        public static Rect Row(int index, bool selected, out bool clicked, float height = RowHeight)
        {
            Rect rect = GUILayoutUtility.GetRect(10f, height, GUILayout.ExpandWidth(true));
            Event e = Event.current;
            if (e.type == EventType.Repaint)
            {
                if (selected) EditorGUI.DrawRect(rect, RowSelected);
                else if (rect.Contains(e.mousePosition)) EditorGUI.DrawRect(rect, RowHover);
                else if ((index & 1) == 1) EditorGUI.DrawRect(rect, RowZebra);
            }

            clicked = false;
            if (e.type == EventType.MouseDown && e.button == 0 && rect.Contains(e.mousePosition))
            {
                clicked = true;
                GUI.FocusControl(null);
                e.Use();
            }
            return rect;
        }

        /// <summary>
        /// Reserves one row and paints its zebra / hover background without consuming the mouse, so buttons and
        /// fields drawn inside it keep working. Use <see cref="Row"/> for rows that are selected by clicking.
        /// </summary>
        public static Rect PlainRow(int index, float height = RowHeight)
        {
            Rect rect = GUILayoutUtility.GetRect(10f, height, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                if (rect.Contains(Event.current.mousePosition)) EditorGUI.DrawRect(rect, RowHover);
                else if ((index & 1) == 1) EditorGUI.DrawRect(rect, RowZebra);
            }
            return rect;
        }

        /// <summary>True when the row was right-clicked (use it to open a context menu).</summary>
        public static bool RowContextClick(Rect rect)
        {
            Event e = Event.current;
            if (e.type == EventType.ContextClick && rect.Contains(e.mousePosition))
            {
                e.Use();
                return true;
            }
            return false;
        }

        /// <summary>Cuts <paramref name="width"/> off the left of <paramref name="rect"/> and returns that slice.</summary>
        public static Rect TakeLeft(ref Rect rect, float width)
        {
            width = Mathf.Min(width, Mathf.Max(0f, rect.width));
            var slice = new Rect(rect.x, rect.y, width, rect.height);
            rect.x += width;
            rect.width -= width;
            return slice;
        }

        /// <summary>Cuts <paramref name="width"/> off the right of <paramref name="rect"/> and returns that slice.</summary>
        public static Rect TakeRight(ref Rect rect, float width)
        {
            width = Mathf.Min(width, Mathf.Max(0f, rect.width));
            var slice = new Rect(rect.xMax - width, rect.y, width, rect.height);
            rect.width -= width;
            return slice;
        }

        public static Rect Inset(Rect rect, float x, float y) => new Rect(rect.x + x, rect.y + y, rect.width - x * 2f, rect.height - y * 2f);

        /// <summary>Small filled tag, e.g. "AES", "BACKUP", "OPEN".</summary>
        public static void Pill(Rect rect, string text, Color color)
        {
            if (Event.current.type != EventType.Repaint || string.IsNullOrEmpty(text)) return;
            var content = new GUIContent(text);
            float width = Mathf.Min(rect.width, GameCoreDashboardStyles.BadgeStyle.CalcSize(content).x + 6f);
            var pill = new Rect(rect.x, rect.y + (rect.height - 15f) * 0.5f, width, 15f);
            EditorGUI.DrawRect(pill, color);
            Color prev = GUI.contentColor;
            GUI.contentColor = Color.white;
            GUI.Label(pill, content, GameCoreDashboardStyles.BadgeStyle);
            GUI.contentColor = prev;
        }

        public static float PillWidth(string text) => GameCoreDashboardStyles.BadgeStyle.CalcSize(new GUIContent(text)).x + 10f;

        /// <summary>Thin horizontal usage bar (pool fill, volume level).</summary>
        public static void Bar(Rect rect, float fill, Color color)
        {
            if (Event.current.type != EventType.Repaint) return;
            var track = new Rect(rect.x, rect.y + (rect.height - 6f) * 0.5f, rect.width, 6f);
            EditorGUI.DrawRect(track, EditorGUIUtility.isProSkin ? new Color(0f, 0f, 0f, 0.35f) : new Color(0f, 0f, 0f, 0.15f));
            track.width *= Mathf.Clamp01(fill);
            EditorGUI.DrawRect(track, color);
        }

        public static void HorizontalLine()
        {
            Rect r = GUILayoutUtility.GetRect(1f, 1f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(r, Line);
        }

        /// <summary>Column header strip. Returns the rect so the caller can slice it with TakeLeft / TakeRight.</summary>
        public static Rect HeaderRow()
        {
            Rect rect = GUILayoutUtility.GetRect(10f, 20f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(rect, EditorGUIUtility.isProSkin ? new Color(0.16f, 0.16f, 0.16f) : new Color(0.72f, 0.72f, 0.72f));
                EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), Line);
            }
            return rect;
        }

        /// <summary>Clickable column header; shows an arrow when it is the active sort column. Returns true when clicked.</summary>
        public static bool SortHeader(Rect rect, string text, bool active, bool ascending, bool rightAligned = false)
        {
            string label = active ? text + (ascending ? " ▲" : " ▼") : text;
            GUIStyle style = HeaderLabel;
            TextAnchor prev = style.alignment;
            style.alignment = rightAligned ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
            bool clicked = GUI.Button(rect, label, style);
            style.alignment = prev;
            return clicked;
        }

        // ---------------------------------------------------------------- panes

        /// <summary>Centered message for an empty list or a detail pane with nothing selected.</summary>
        public static void EmptyStateFill(string message)
        {
            GUILayout.FlexibleSpace();
            GUILayout.Label(message, EmptyState, GUILayout.ExpandWidth(true));
            GUILayout.FlexibleSpace();
        }

        /// <summary>Bottom status strip. <paramref name="type"/> tints the text.</summary>
        public static void StatusBar(string left, string right = null, MessageType type = MessageType.None)
        {
            Rect rect = GUILayoutUtility.GetRect(10f, 20f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(rect, EditorGUIUtility.isProSkin ? new Color(0.16f, 0.16f, 0.16f) : new Color(0.72f, 0.72f, 0.72f));
                EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 1f), Line);
            }

            if (!string.IsNullOrEmpty(right))
            {
                Rect rightRect = TakeRight(ref rect, Mathf.Min(rect.width * 0.5f, StatusBarLabel.CalcSize(new GUIContent(right)).x + 8f));
                TextAnchor prev = StatusBarLabel.alignment;
                StatusBarLabel.alignment = TextAnchor.MiddleRight;
                GUI.Label(rightRect, right, StatusBarLabel);
                StatusBarLabel.alignment = prev;
            }

            Color prevColor = GUI.contentColor;
            if (type == MessageType.Error) GUI.contentColor = new Color(1f, 0.45f, 0.42f);
            else if (type == MessageType.Warning) GUI.contentColor = new Color(1f, 0.78f, 0.35f);
            GUI.Label(rect, left ?? "", StatusBarLabel);
            GUI.contentColor = prevColor;
        }

        /// <summary>
        /// Begins the left pane of a split view. Call <see cref="SplitDivider"/> between the panes and
        /// <see cref="EndSplit"/> at the end. Both panes stretch to the full available height.
        /// </summary>
        public static void BeginSplit(SplitState state, float totalWidth)
        {
            state.LeftWidth = Mathf.Clamp(state.LeftWidth, state.MinLeft, Mathf.Max(state.MinLeft, totalWidth - state.MinRight));
            EditorGUILayout.BeginHorizontal(GUILayout.ExpandHeight(true));
            EditorGUILayout.BeginVertical(GUILayout.Width(state.LeftWidth), GUILayout.ExpandHeight(true));
        }

        /// <summary>Ends the left pane, draws the draggable divider and begins the right pane.</summary>
        public static void SplitDivider(SplitState state)
        {
            EditorGUILayout.EndVertical();

            Rect line = GUILayoutUtility.GetRect(1f, 1f, GUILayout.Width(1f), GUILayout.ExpandHeight(true));
            var grab = new Rect(line.x - 3f, line.y, 7f, line.height);
            EditorGUIUtility.AddCursorRect(grab, MouseCursor.ResizeHorizontal);
            Event e = Event.current;
            if (e.type == EventType.Repaint) EditorGUI.DrawRect(line, Line);
            if (e.type == EventType.MouseDown && e.button == 0 && grab.Contains(e.mousePosition))
            {
                state.Dragging = true;
                e.Use();
            }
            else if (state.Dragging && e.type == EventType.MouseDrag)
            {
                state.LeftWidth += e.delta.x;
                e.Use();
                GUI.changed = true;
            }
            else if (state.Dragging && e.rawType == EventType.MouseUp)
            {
                state.Dragging = false;
            }

            EditorGUILayout.BeginVertical(GUILayout.ExpandHeight(true));
        }

        public static void EndSplit()
        {
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();
        }

        // ---------------------------------------------------------------- misc

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024f).ToString("0.0") + " KB";
            return (bytes / (1024f * 1024f)).ToString("0.00") + " MB";
        }

        public static string FormatAge(DateTime time)
        {
            if (time == default) return "";
            TimeSpan age = DateTime.Now - time;
            if (age.TotalSeconds < 60) return "just now";
            if (age.TotalMinutes < 60) return (int)age.TotalMinutes + " min ago";
            if (age.TotalHours < 24) return (int)age.TotalHours + " h ago";
            if (age.TotalDays < 7) return (int)age.TotalDays + " d ago";
            return time.ToString("yyyy-MM-dd");
        }

        /// <summary>Labelled read-only value that can be selected and copied.</summary>
        public static void Field(string label, string value, float labelWidth = 90f)
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(label, RowLabelMuted, GUILayout.Width(labelWidth), GUILayout.Height(18f));
            EditorGUILayout.SelectableLabel(value ?? "", RowLabel, GUILayout.Height(18f), GUILayout.ExpandWidth(true));
            EditorGUILayout.EndHorizontal();
        }
    }
}
#endif
