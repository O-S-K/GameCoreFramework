using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Pooling
{
    /// <summary>
    /// Scene-visible installer for GameCore.Pooling (Sync Prefab & Async Addressables pools, RecycleOldest, Spread Prewarm).
    /// </summary>
    public sealed class PoolingInstallerBehaviour : MonoModuleInstaller
    {
        [Header("Pool Configuration")]
        [SerializeField] private PoolCatalogSO _poolCatalog;

        public void Configure(PoolCatalogSO catalog) => _poolCatalog = catalog;

        public override void Install(ServiceContainer container)
        {
            container.Install(new PoolingModuleInstaller(_poolCatalog));
        }
    }
}
