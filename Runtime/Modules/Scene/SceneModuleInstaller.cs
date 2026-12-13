using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GameCore.Scene
{
    public sealed class SceneModuleInstaller : IModuleInstaller
    {
        private readonly bool _useAddressables;
        private readonly ISceneTransition _defaultTransition;

        public SceneModuleInstaller(bool useAddressables = false, ISceneTransition defaultTransition = null)
        {
            _useAddressables = useAddressables;
            _defaultTransition = defaultTransition;
        }

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<ISceneLoader>(scope =>
            {
                scope.TryResolve<IEventBus>(out var bus);
                scope.TryResolve<ILogService>(out var log);
                scope.TryResolve<ISceneTransition>(out var registeredTransition);
                var effectiveTransition = _defaultTransition ?? registeredTransition;
#if GAMECORE_ADDRESSABLES
                if (_useAddressables)
                    return new AddressablesSceneLoader(bus, log, effectiveTransition);
#else
                if (_useAddressables)
                    log?.Error("useAddressables is enabled but the Addressables package (com.unity.addressables) is not installed. Falling back to UnitySceneLoader (Build Settings scenes).", "Scene");
#endif
                return new UnitySceneLoader(bus, log, effectiveTransition);
            });
        }
    }
}
