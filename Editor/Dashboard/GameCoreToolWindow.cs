#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard
{
    /// <summary>
    /// Hosts one Hub tab in its own dockable window (e.g. "GameCore Storage"), so a module tool can stay open
    /// next to the Game view. The tab instance is separate from the one inside the Hub.
    /// </summary>
    public sealed class GameCoreToolWindow : EditorWindow
    {
        [SerializeField] private string _tabTypeName;
        private IGameCoreDashboardTab _tab;

        public IGameCoreDashboardTab Tab => _tab;

        public static GameCoreToolWindow Open<TTab>(string title, Vector2 minSize) where TTab : IGameCoreDashboardTab, new()
        {
            string typeName = typeof(TTab).AssemblyQualifiedName;
            foreach (GameCoreToolWindow existing in Resources.FindObjectsOfTypeAll<GameCoreToolWindow>())
            {
                if (existing._tabTypeName == typeName)
                {
                    existing.Show();
                    existing.Focus();
                    return existing;
                }
            }

            var window = CreateInstance<GameCoreToolWindow>();
            window._tabTypeName = typeName;
            window.titleContent = new GUIContent(title);
            window.minSize = minSize;
            window.CreateTab();
            window.Show();
            return window;
        }

        private void OnEnable()
        {
            // Recreate the tab after a domain reload.
            if (_tab == null && !string.IsNullOrEmpty(_tabTypeName))
                CreateTab();
        }

        private void OnDisable()
        {
            if (_tab == null) return;
            try { _tab.OnDisable(); }
            catch (Exception ex) { Debug.LogException(ex); }
            _tab = null;
        }

        private void CreateTab()
        {
            Type type = Type.GetType(_tabTypeName);
            if (type == null) return;
            try
            {
                _tab = (IGameCoreDashboardTab)Activator.CreateInstance(type);
                _tab.OnEnable();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                _tab = null;
            }
        }

        private void OnInspectorUpdate()
        {
            if (_tab == null) return;
            try { _tab.OnInspectorUpdate(); }
            catch (Exception ex) { Debug.LogException(ex); }
            if (Application.isPlaying) Repaint();
        }

        private void OnGUI()
        {
            if (_tab == null)
            {
                EditorGUILayout.HelpBox("This tool could not be created. Close the window and open it again from the GameCore menu.", MessageType.Warning);
                return;
            }

            GameCoreEditorUI.PaneWidth = position.width - 14f; // leaves room for a vertical scrollbar inside the tab
            GameCoreEditorUI.RepaintHost = Repaint;

            if (_tab is IGameCoreFillTab)
            {
                GUILayout.BeginVertical(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                try
                {
                    _tab.OnGUI();
                }
                catch (Exception ex) when (!(ex is ExitGUIException))
                {
                    Debug.LogException(ex);
                }
                GUILayout.EndVertical();
            }
            else
            {
                _tab.OnGUI();
            }
        }
    }
}
#endif
