using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;
using UnityEngine.UI;

namespace GameCore.UI
{
    public sealed class UIModuleInstaller : IModuleInstaller
    {
        private readonly IUIViewCatalog _catalog;
        private readonly UIRootConfig? _rootConfig;
        private readonly IUITransition _transition;
        private readonly UIRoot _sceneRoot;

        public UIModuleInstaller(IUIViewCatalog catalog = null, UIRootConfig? rootConfig = null, IUITransition transition = null, UIRoot sceneRoot = null)
        {
            _catalog = catalog;
            _rootConfig = rootConfig;
            _transition = transition;
            _sceneRoot = sceneRoot;
        }

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<IUIService>(scope =>
            {
                scope.TryResolve<IEventBus>(out var bus);
                scope.TryResolve<ILogService>(out var log);
                scope.TryResolve<IUITransition>(out var registeredTransition);
                return new UIService(
                    scope,
                    scope.Resolve<IAssetProvider>(),
                    _catalog,
                    _rootConfig,
                    _transition ?? registeredTransition,
                    bus,
                    log,
                    _sceneRoot);
            });
            container.RegisterSingleton<IUIFocusService>(scope => scope.Resolve<IUIService>() as IUIFocusService);
        }
    }
}
