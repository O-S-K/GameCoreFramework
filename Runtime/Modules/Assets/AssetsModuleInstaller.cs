using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Assets
{
    public sealed class AssetsModuleInstaller : IModuleInstaller
    {
        private readonly bool _useAddressables;

        public AssetsModuleInstaller(bool useAddressables = true)
        {
            _useAddressables = useAddressables;
        }

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<IAssetProvider>(scope =>
            {
                scope.TryResolve<ILogService>(out var log);
#if GAMECORE_ADDRESSABLES
                if (_useAddressables)
                    return new AddressablesAssetProvider(log);
#else
                if (_useAddressables)
                    log?.Error("useAddressables is enabled but the Addressables package (com.unity.addressables) is not installed. Falling back to ResourcesAssetProvider.", "Assets");
#endif
                return new ResourcesAssetProvider();
            });

            // Transient IAssetScope so every SceneScope / View gets its own auto-releasing scope
            container.RegisterTransient<IAssetScope>(scope =>
                scope.Resolve<IAssetProvider>().CreateScope());
        }
    }
}
