using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.UI
{
    /// <summary>
    /// Scene-visible installer for GameCore.UI binding directly to a Scene UIRoot (with strict 0/1 iPad CanvasScaler) and UICatalogSO.
    /// </summary>
    public sealed class UIInstallerBehaviour : MonoModuleInstaller
    {
        [Header("Scene UI Root & Catalog")]
        [SerializeField] private UIRoot _sceneUIRoot;
        [SerializeField] private UICatalogSO _uiCatalog;

        [Header("Transition")]
        [SerializeField] private bool _useFadeTransition = true;
        [SerializeField, Min(0.01f)] private float _fadeDuration = 0.14f;

        public void Configure(UIRoot sceneRoot, UICatalogSO catalog, bool useFade = true, float fadeDuration = 0.14f)
        {
            _sceneUIRoot = sceneRoot;
            _uiCatalog = catalog;
            _useFadeTransition = useFade;
            _fadeDuration = fadeDuration;
        }

        public static System.Func<IUITransition, IUITransition> RuntimeUITransitionDecorator;

        public override void Install(ServiceContainer container)
        {
            IUITransition fallback = _useFadeTransition
                ? new CanvasGroupFadeTransition(_fadeDuration)
                : new InstantUITransition();

            var decorator = RuntimeUITransitionDecorator ?? GameCoreRoot.RuntimeUITransitionDecorator;
            IUITransition transition = decorator != null ? decorator(fallback) : fallback;

            UIRootConfig cfg = _sceneUIRoot != null ? _sceneUIRoot.Config : UIRootConfig.PortraitOverlay;
            container.Install(new UIModuleInstaller(_uiCatalog, cfg, transition, _sceneUIRoot));
        }
    }
}
