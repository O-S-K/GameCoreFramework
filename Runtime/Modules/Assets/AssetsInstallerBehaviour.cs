using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Assets
{
    /// <summary>
    /// Scene-visible installer for GameCore.Assets (Addressables or Resources provider + IAssetScope).
    /// </summary>
    public sealed class AssetsInstallerBehaviour : MonoModuleInstaller
    {
        [Header("Asset Provider Settings")]
        [SerializeField] private bool _useAddressables = false;

        public void Configure(bool useAddressables) => _useAddressables = useAddressables;

        public override void Install(ServiceContainer container)
        {
            container.Install(new AssetsModuleInstaller(_useAddressables));
        }
    }
}
