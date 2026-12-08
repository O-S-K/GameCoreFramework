using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Scene
{
    /// <summary>
    /// Scene-visible installer for GameCore.Scene (Multi-scene Single+Additive, MinDuration, ActivationGate, Addressables).
    /// </summary>
    public sealed class SceneInstallerBehaviour : MonoModuleInstaller
    {
        [Header("Scene Loader Settings")]
        [SerializeField] private bool _useAddressablesScenes = false;

        public void Configure(bool useAddressables) => _useAddressablesScenes = useAddressables;

        public override void Install(ServiceContainer container)
        {
            container.Install(new SceneModuleInstaller(_useAddressablesScenes));
        }
    }
}
