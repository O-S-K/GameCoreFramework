using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Pooling
{
    public sealed class PoolingModuleInstaller : IModuleInstaller
    {
        private readonly PoolCatalogSO _catalog;

        public PoolingModuleInstaller(PoolCatalogSO catalog = null) => _catalog = catalog;

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<IPrefabPoolService>(scope =>
            {
                scope.TryResolve<ITimeService>(out var time);
                scope.TryResolve<IEventBus>(out var bus);
                scope.TryResolve<ILogService>(out var log);
                return new PrefabPoolService(scope.Resolve<IAssetProvider>(), time, bus, _catalog, log);
            });
        }
    }
}
