using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;

namespace GameCore.Storage
{
    /// <summary>
    /// Flexible multi-format, multi-location storage orchestrator with WebGL auto-routing, ThreadPool Compress/Encrypt,
    /// multi-migrator support, TryLoad, DeleteAll, and Cloud Save raw export/import.
    /// Pipeline: Serialize (Json/Xml/Raw/Binary/Custom) -> Compress (optional GZip) -> Encrypt (optional AES-256 + HMAC) -> Backend.
    /// </summary>
    public sealed class StorageService : IStorageService, IInitializable
    {
        private readonly Dictionary<StorageFormat, ISerializer> _serializers = new(4);
        private readonly List<IStorageBackend> _backends = new(4);
        private readonly ICompressor _compressor;
        private readonly IEncryptor _encryptor;
        private readonly IReadOnlyList<ISaveMigrator> _migrators;
        private readonly ILogService _log;

        public StorageOptions DefaultOptions { get; set; }

        public StorageService(
            StorageOptions? defaultOptions = null,
            ICompressor compressor = null,
            IEncryptor encryptor = null,
            IReadOnlyList<ISaveMigrator> migrators = null,
            ILogService log = null)
        {
            DefaultOptions = defaultOptions ?? StorageOptions.Default;
            _compressor = compressor ?? new GZipCompressor();
            _encryptor = encryptor ?? new NoOpEncryptor();
            _migrators = migrators;
            _log = log;

            RegisterSerializer(new NewtonsoftJsonSerializer());
            RegisterSerializer(new XmlDataSerializer());
            RegisterSerializer(new RawTextSerializer());
            RegisterSerializer(new BinaryDataSerializer());

            RegisterBackend(new LocalFileBackend(log));
            RegisterBackend(new PlayerPrefsBackend());
        }

        public void Initialize()
        {
            for (int i = 0; i < _backends.Count; i++)
                _backends[i].CleanupTempFiles(DefaultOptions);
        }

        public void RegisterSerializer(ISerializer serializer)
        {
            if (serializer == null) throw new ArgumentNullException(nameof(serializer));
            _serializers[serializer.Format] = serializer;
        }

        public void RegisterBackend(IStorageBackend backend)
        {
            if (backend == null) throw new ArgumentNullException(nameof(backend));
            _backends.Insert(0, backend);
        }

        public bool Save<T>(string key, T data, StorageOptions? options = null)
        {
            var opt = NormalizeOptionsForPlatform(options ?? DefaultOptions);
            try
            {
                byte[] serialized = ResolveSerializer(opt.Format).Serialize(data);
                byte[] payload = ApplyPostSerializePipeline(serialized, opt);
                ResolveBackend(opt.Location).WriteBytes(key, payload, opt);
                return true;
            }
            catch (Exception ex)
            {
                _log?.Error($"Save failed for '{key}' ({opt.Location}/{opt.Format}): {ex}", "Storage");
                return false;
            }
        }

        public T Load<T>(string key, T defaultValue = default, StorageOptions? options = null)
        {
            return TryLoad<T>(key, out var loaded, options) ? loaded : defaultValue;
        }

        public bool TryLoad<T>(string key, out T data, StorageOptions? options = null)
        {
            var opt = NormalizeOptionsForPlatform(options ?? DefaultOptions);
            var backend = ResolveBackend(opt.Location);
            try
            {
                byte[] payload = backend.ReadBytes(key, opt);
                if (payload == null)
                {
                    data = default;
                    return false;
                }

                byte[] plain = ApplyPreDeserializePipeline(payload, opt);
                return TryDeserializeAndMigrate(plain, opt, out data);
            }
            catch (Exception ex)
            {
                _log?.Error($"Load failed for '{key}' ({opt.Location}/{opt.Format}): {ex}", "Storage");
                return TryRecoverBackup(backend, key, opt, out data);
            }
        }

        public async UniTask<bool> SaveAsync<T>(string key, T data, StorageOptions? options = null, CancellationToken ct = default)
        {
            var opt = NormalizeOptionsForPlatform(options ?? DefaultOptions);
            try
            {
                // Serialize on caller thread for thread-safe snapshot of mutable game state
                byte[] serialized = ResolveSerializer(opt.Format).Serialize(data);

                // Offload CPU-heavy GZip + AES-HMAC off Main Thread (except WebGL)
                byte[] payload;
#if UNITY_WEBGL
                payload = ApplyPostSerializePipeline(serialized, opt);
#else
                if (opt.Compress || opt.Encrypt)
                {
                    payload = await UniTask.RunOnThreadPool(() =>
                    {
                        ct.ThrowIfCancellationRequested();
                        return ApplyPostSerializePipeline(serialized, opt);
                    }, cancellationToken: ct);
                }
                else
                {
                    payload = serialized;
                }
#endif

                await ResolveBackend(opt.Location).WriteBytesAsync(key, payload, opt, ct);
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log?.Error($"SaveAsync failed for '{key}' ({opt.Location}/{opt.Format}): {ex}", "Storage");
                return false;
            }
        }

        public async UniTask<T> LoadAsync<T>(string key, T defaultValue = default, StorageOptions? options = null, CancellationToken ct = default)
        {
            var (found, data) = await TryLoadAsync<T>(key, options, ct);
            return found ? data : defaultValue;
        }

        public async UniTask<(bool found, T data)> TryLoadAsync<T>(string key, StorageOptions? options = null, CancellationToken ct = default)
        {
            var opt = NormalizeOptionsForPlatform(options ?? DefaultOptions);
            var backend = ResolveBackend(opt.Location);
            try
            {
                byte[] payload = await backend.ReadBytesAsync(key, opt, ct);
                if (payload == null) return (false, default);

                byte[] plain;
#if UNITY_WEBGL
                plain = ApplyPreDeserializePipeline(payload, opt);
#else
                if (opt.Encrypt || opt.Compress)
                {
                    plain = await UniTask.RunOnThreadPool(() =>
                    {
                        ct.ThrowIfCancellationRequested();
                        return ApplyPreDeserializePipeline(payload, opt);
                    }, cancellationToken: ct);
                }
                else
                {
                    plain = payload;
                }
#endif

                bool ok = TryDeserializeAndMigrate<T>(plain, opt, out var result);
                return (ok, result);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log?.Error($"LoadAsync failed for '{key}' ({opt.Location}/{opt.Format}): {ex}", "Storage");
                bool recovered = TryRecoverBackup<T>(backend, key, opt, out var backupData);
                return (recovered, backupData);
            }
        }

        public bool Exists(string key, StorageOptions? options = null)
        {
            var opt = NormalizeOptionsForPlatform(options ?? DefaultOptions);
            return ResolveBackend(opt.Location).Exists(key, opt);
        }

        public void Delete(string key, StorageOptions? options = null)
        {
            var opt = NormalizeOptionsForPlatform(options ?? DefaultOptions);
            ResolveBackend(opt.Location).Delete(key, opt);
        }

        public void DeleteAll(StorageOptions? options = null)
        {
            var opt = NormalizeOptionsForPlatform(options ?? DefaultOptions);
            ResolveBackend(opt.Location).DeleteAll(opt);
        }

        public string[] ListKeys(StorageOptions? options = null)
        {
            var opt = NormalizeOptionsForPlatform(options ?? DefaultOptions);
            return ResolveBackend(opt.Location).ListKeys(opt);
        }

        public byte[] ExportRawBytes(string key, StorageOptions? options = null)
        {
            var opt = NormalizeOptionsForPlatform(options ?? DefaultOptions);
            try
            {
                return ResolveBackend(opt.Location).ReadBytes(key, opt);
            }
            catch (Exception ex)
            {
                _log?.Error($"ExportRawBytes failed for '{key}': {ex.Message}", "Storage");
                return null;
            }
        }

        public bool ImportRawBytes(string key, byte[] rawBytes, StorageOptions? options = null)
        {
            if (rawBytes == null || rawBytes.Length == 0) return false;
            var opt = NormalizeOptionsForPlatform(options ?? DefaultOptions);
            try
            {
                ResolveBackend(opt.Location).WriteBytes(key, rawBytes, opt);
                return true;
            }
            catch (Exception ex)
            {
                _log?.Error($"ImportRawBytes failed for '{key}': {ex.Message}", "Storage");
                return false;
            }
        }

        private static StorageOptions NormalizeOptionsForPlatform(StorageOptions opt)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            // On WebGL, browser IndexedDB via PlayerPrefs is far safer than raw File I/O without FS.syncfs.
            if (opt.Location == StorageLocation.PersistentData)
                opt.Location = StorageLocation.PlayerPrefs;
#endif
            return opt;
        }

        private byte[] ApplyPostSerializePipeline(byte[] bytes, StorageOptions opt)
        {
            if (opt.Compress) bytes = _compressor.Compress(bytes);
            if (opt.Encrypt) bytes = _encryptor.Encrypt(bytes);
            return bytes;
        }

        private byte[] ApplyPreDeserializePipeline(byte[] payload, StorageOptions opt)
        {
            byte[] bytes = payload;
            if (opt.Encrypt) bytes = _encryptor.Decrypt(bytes);
            if (opt.Compress) bytes = _compressor.Decompress(bytes);
            return bytes;
        }

        private bool TryDeserializeAndMigrate<T>(byte[] plainBytes, StorageOptions opt, out T data)
        {
            data = ResolveSerializer(opt.Format).Deserialize<T>(plainBytes);
            if (data == null) return false;

            if (_migrators != null && data is IVersionedData versioned)
            {
                for (int i = 0; i < _migrators.Count; i++)
                {
                    var migrator = _migrators[i];
                    if (migrator.CanMigrate(typeof(T), versioned.SchemaVersion))
                    {
                        data = (T)migrator.Migrate(typeof(T), data, versioned.SchemaVersion);
                        versioned = data as IVersionedData;
                        if (versioned == null) break;
                    }
                }
            }

            return true;
        }

        private bool TryRecoverBackup<T>(IStorageBackend backend, string key, StorageOptions opt, out T recovered)
        {
            if (backend is LocalFileBackend local && opt.KeepBackup)
            {
                local.PreserveCorrupt(key, opt);
                try
                {
                    byte[] bakBytes = local.ReadBackupOnly(key, opt);
                    if (bakBytes != null)
                    {
                        _log?.Warn($"Recovered '{key}' from .bak backup after primary corruption.", "Storage");
                        byte[] plain = ApplyPreDeserializePipeline(bakBytes, opt);
                        return TryDeserializeAndMigrate(plain, opt, out recovered);
                    }
                }
                catch (Exception bakEx)
                {
                    _log?.Error($"Backup recovery failed for '{key}': {bakEx}", "Storage");
                }
            }

            recovered = default;
            return false;
        }

        private ISerializer ResolveSerializer(StorageFormat format)
        {
            if (_serializers.TryGetValue(format, out var serializer))
                return serializer;
            throw new InvalidOperationException($"[StorageService] No serializer registered for '{format}'.");
        }

        private IStorageBackend ResolveBackend(StorageLocation location)
        {
            for (int i = 0; i < _backends.Count; i++)
            {
                if (_backends[i].Supports(location))
                    return _backends[i];
            }
            throw new InvalidOperationException($"[StorageService] No backend registered for '{location}'.");
        }
    }

    /// <summary>
    /// Debounced auto-save manager: coalesces rapid data mutations into a single disk write (scoped per Location+SubFolder+Key!)
    /// and guarantees immediate synchronous flush when the app pauses or quits.
    /// </summary>
    public sealed class AutoSaveService : IAutoSaveService, IInitializable, IUnscaledTickable
    {
        private sealed class DirtyEntry
        {
            public string CompositeKey;
            public Func<UniTask> SaveAsyncAction;
            public Action SaveSyncAction;
            public float RemainingSeconds;
            public float DefaultDebounceSeconds;
        }

        private readonly IStorageService _storage;
        private readonly AppBootstrapper _bootstrapper;
        private readonly Dictionary<string, DirtyEntry> _registeredSources = new(8);
        private readonly Dictionary<string, DirtyEntry> _dirty = new(16);
        private readonly List<DirtyEntry> _dueBuffer = new(8);

        public AutoSaveService(IStorageService storage, AppBootstrapper bootstrapper = null)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _bootstrapper = bootstrapper;
        }

        public void Initialize()
        {
            if (_bootstrapper != null)
            {
                _bootstrapper.OnPauseChanged += HandlePauseChanged;
                _bootstrapper.OnQuitting += FlushAllImmediate;
            }
        }

        public void RegisterSource<T>(string key, Func<T> dataSnapshotProvider, StorageOptions? options = null, float defaultDebounceSeconds = 1.5f)
        {
            if (string.IsNullOrEmpty(key) || dataSnapshotProvider == null) return;

            var effectiveOpt = options ?? _storage.DefaultOptions;
            string compositeKey = $"{effectiveOpt.Location}|{effectiveOpt.SubFolder}|{effectiveOpt.CustomRootPath}|{key}";

            _registeredSources[key] = new DirtyEntry
            {
                CompositeKey = compositeKey,
                DefaultDebounceSeconds = Math.Max(0.1f, defaultDebounceSeconds),
                RemainingSeconds = Math.Max(0.1f, defaultDebounceSeconds),
                SaveAsyncAction = () => _storage.SaveAsync(key, dataSnapshotProvider(), options),
                SaveSyncAction = () => _storage.Save(key, dataSnapshotProvider(), options)
            };
        }

        public void MarkDirty(string key, float? debounceSeconds = null)
        {
            if (string.IsNullOrEmpty(key) || !_registeredSources.TryGetValue(key, out var entry))
                return;

            entry.RemainingSeconds = Math.Max(0.1f, debounceSeconds ?? entry.DefaultDebounceSeconds);
            _dirty[entry.CompositeKey] = entry;
        }

        public void MarkDirty<T>(string key, Func<T> dataSnapshotProvider, StorageOptions? options = null, float debounceSeconds = 1.5f)
        {
            if (string.IsNullOrEmpty(key) || dataSnapshotProvider == null) return;

            var effectiveOpt = options ?? _storage.DefaultOptions;
            string compositeKey = $"{effectiveOpt.Location}|{effectiveOpt.SubFolder}|{effectiveOpt.CustomRootPath}|{key}";

            _dirty[compositeKey] = new DirtyEntry
            {
                CompositeKey = compositeKey,
                DefaultDebounceSeconds = Math.Max(0.1f, debounceSeconds),
                RemainingSeconds = Math.Max(0.1f, debounceSeconds),
                SaveAsyncAction = () => _storage.SaveAsync(key, dataSnapshotProvider(), options),
                SaveSyncAction = () => _storage.Save(key, dataSnapshotProvider(), options)
            };
        }

        public void UnscaledTick(float unscaledDeltaTime)
        {
            if (_dirty.Count == 0) return;

            _dueBuffer.Clear();
            foreach (var entry in _dirty.Values)
            {
                entry.RemainingSeconds -= unscaledDeltaTime;
                if (entry.RemainingSeconds <= 0f)
                    _dueBuffer.Add(entry);
            }

            for (int i = 0; i < _dueBuffer.Count; i++)
            {
                var entry = _dueBuffer[i];
                _dirty.Remove(entry.CompositeKey);
                entry.SaveAsyncAction().Forget();
            }
            _dueBuffer.Clear();
        }

        public async UniTask FlushAllAsync(CancellationToken ct = default)
        {
            if (_dirty.Count == 0) return;
            var snapshot = new List<DirtyEntry>(_dirty.Values);
            _dirty.Clear();

            for (int i = 0; i < snapshot.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await snapshot[i].SaveAsyncAction();
            }
        }

        public void FlushAllImmediate()
        {
            if (_dirty.Count == 0) return;
            var snapshot = new List<DirtyEntry>(_dirty.Values);
            _dirty.Clear();

            for (int i = 0; i < snapshot.Count; i++)
                snapshot[i].SaveSyncAction();
        }

        public void Dispose()
        {
            FlushAllImmediate();
            if (_bootstrapper != null)
            {
                _bootstrapper.OnPauseChanged -= HandlePauseChanged;
                _bootstrapper.OnQuitting -= FlushAllImmediate;
            }
        }

        private void HandlePauseChanged(bool isPaused)
        {
            if (isPaused)
                FlushAllImmediate();
        }
    }

    public sealed class StorageModuleInstaller : IModuleInstaller
    {
        private readonly StorageOptions _defaultOptions;
        private readonly string _encryptionPassphrase;

        public StorageModuleInstaller(string encryptionPassphrase = null, StorageOptions? defaultOptions = null)
        {
            _encryptionPassphrase = encryptionPassphrase;
            _defaultOptions = defaultOptions ?? StorageOptions.Default;
        }

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<IStorageService>(scope =>
            {
                scope.TryResolve<ILogService>(out var log);
                var migrators = scope.ResolveAll<ISaveMigrator>();
                IEncryptor encryptor = string.IsNullOrEmpty(_encryptionPassphrase)
                    ? new NoOpEncryptor()
                    : new AesEncryptor(_encryptionPassphrase);
                return new StorageService(_defaultOptions, new GZipCompressor(), encryptor, migrators, log);
            });

            container.RegisterSingleton<IAutoSaveService>(scope =>
            {
                scope.TryResolve<AppBootstrapper>(out var boot);
                return new AutoSaveService(scope.Resolve<IStorageService>(), boot);
            });
        }
    }
}
