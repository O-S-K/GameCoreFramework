using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Audio
{
    public sealed class AudioModuleInstaller : IModuleInstaller
    {
        private readonly AudioLibrarySO _library;
        private readonly int _initialPoolSize;

        public AudioModuleInstaller(AudioLibrarySO library = null, int initialPoolSize = 16)
        {
            _library = library;
            _initialPoolSize = initialPoolSize;
        }

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<IAudioService>(scope =>
            {
                scope.TryResolve<IStorageService>(out var storage);
                scope.TryResolve<AppBootstrapper>(out var boot);
                scope.TryResolve<ILogService>(out var log);
                return new AudioService(scope.Resolve<IAssetProvider>(), storage, _library, boot, log, _initialPoolSize);
            });
        }
    }
}
