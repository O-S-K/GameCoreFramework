#if UNITY_EDITOR
using GameCore.Abstractions;
using GameCore.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;

namespace GameCore.Editor
{
    /// <summary>
    /// One-click Scene setup so starting any new scene takes 1 click instead of wiring 8 objects by hand.
    /// </summary>
    public static class GameCoreQuickSetup
    {
        [MenuItem("GameCore/Quick Setup Scene (Portrait 1080x1920)", false, 0)]
        public static void SetupPortraitScene() => SetupSceneInternal(UIRootConfig.PortraitOverlay);

        [MenuItem("GameCore/Quick Setup Scene (Landscape 1920x1080)", false, 1)]
        public static void SetupLandscapeScene() => SetupSceneInternal(UIRootConfig.LandscapeOverlay);

        private static void SetupSceneInternal(UIRootConfig uiConfig)
        {
            // 1. Ensure UIRoot (Adaptive 0/1 + iPad 4:3)
            var uiRoot = Object.FindFirstObjectByType<UIRoot>();
            if (uiRoot == null)
            {
                var uiGo = new GameObject("=== UI ROOT (0-1 Adaptive + iPad) ===");
                Undo.RegisterCreatedObjectUndo(uiGo, "Create GameCore UIRoot");
                uiRoot = uiGo.AddComponent<UIRoot>();
                uiRoot.Configure(uiConfig, dontDestroyOnLoad: false);
            }

            // 2. Ensure GameCoreRoot
            var coreRoot = Object.FindFirstObjectByType<GameCoreRoot>();
            if (coreRoot == null)
            {
                var coreGo = new GameObject("=== GAMECORE ===");
                Undo.RegisterCreatedObjectUndo(coreGo, "Create GameCoreRoot");
                coreRoot = coreGo.AddComponent<GameCoreRoot>();
                coreRoot.ConfigureAll(uiRoot, null, null, null);
                Selection.activeGameObject = coreGo;
            }
            else
            {
                Selection.activeGameObject = coreRoot.gameObject;
            }

            // 3. Ensure EventSystem
            if (Object.FindFirstObjectByType<EventSystem>() == null)
            {
                var esGo = new GameObject("EventSystem");
                Undo.RegisterCreatedObjectUndo(esGo, "Create EventSystem");
                esGo.AddComponent<EventSystem>();
                esGo.AddComponent<StandaloneInputModule>();
            }

            Debug.Log("[GameCore] Quick Setup complete! Add your AppBootstrapper subclass onto '=== GAMECORE ===' and start coding with Core.*");
        }
    }
}
#endif
