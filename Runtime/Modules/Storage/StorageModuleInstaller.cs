using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;

namespace GameCore.Storage
{
    public sealed class StorageModuleInstaller : IModuleInstaller
    {
        private readonly StorageOptions _defaultOptions;
        private readonly string _encryptionPassphrase;
        private readonly int _kdfIterations;
        private readonly bool _migratePlaintextSaves;

        /// <param name="migratePlaintextSaves">
        /// Also read unencrypted saves where an encrypted one is expected. Turn it on when an update adds a save key to a game
        /// that shipped without one. Off by default: while on, players can replace an encrypted save with an edited plain one.
        /// </param>
        public StorageModuleInstaller(string encryptionPassphrase = null, StorageOptions? defaultOptions = null,
            int kdfIterations = AesEncryptor.DefaultKdfIterations, bool migratePlaintextSaves = false)
        {
            _migratePlaintextSaves = migratePlaintextSaves;
            _encryptionPassphrase = encryptionPassphrase;
            _kdfIterations = kdfIterations;
            _defaultOptions = defaultOptions ?? StorageOptions.Default;
        }

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<IStorageService>(scope =>
            {
                scope.TryResolve<ILogService>(out var log);
                var migrators = scope.ResolveAll<ISaveMigrator>();
                // A registered ISaveKeyProvider wins, so the passphrase can live outside serialized scene data.
                string passphrase = _encryptionPassphrase;
                if (scope.TryResolve<ISaveKeyProvider>(out var keyProvider))
                {
                    string provided = keyProvider.GetSaveKey();
                    if (!string.IsNullOrEmpty(provided))
                        passphrase = provided;
                }

                IEncryptor encryptor = string.IsNullOrEmpty(passphrase)
                    ? new NoOpEncryptor()
                    : new AesEncryptor(passphrase, _kdfIterations);
                return new StorageService(_defaultOptions, new GZipCompressor(), encryptor, migrators, log, _migratePlaintextSaves);
            });

            container.RegisterSingleton<IAutoSaveService>(scope =>
            {
                scope.TryResolve<AppBootstrapper>(out var boot);
                return new AutoSaveService(scope.Resolve<IStorageService>(), boot);
            });
        }
    }
}
