using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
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
        private readonly bool _migratePlaintextSaves;

        private sealed class WriteOrder { public long Written; }
        private readonly ConcurrentDictionary<string, WriteOrder> _writeOrders = new();
        private long _writeSequence;
        private bool _reportedMissingKey;

        public StorageOptions DefaultOptions { get; set; }

        public StorageService(
            StorageOptions? defaultOptions = null,
            ICompressor compressor = null,
            IEncryptor encryptor = null,
            IReadOnlyList<ISaveMigrator> migrators = null,
            ILogService log = null,
            bool migratePlaintextSaves = false)
        {
            _migratePlaintextSaves = migratePlaintextSaves;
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
            ReportMissingKey(key, opt);
            try
            {
                long sequence = Interlocked.Increment(ref _writeSequence);
                byte[] serialized = ResolveSerializer(opt.Format).Serialize(data);
                byte[] payload = ApplyPostSerializePipeline(serialized, opt);
                var backend = ResolveBackend(opt.Location);
                WriteInOrder(GetWriteOrder(key, opt), sequence, () => backend.WriteBytes(key, payload, opt));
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
            ReportMissingKey(key, opt);
            try
            {
                var order = GetWriteOrder(key, opt);
                long sequence = Interlocked.Increment(ref _writeSequence);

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

                var backend = ResolveBackend(opt.Location);
#if !UNITY_WEBGL
                if (backend is LocalFileBackend local)
                {
                    Action write = local.PrepareWrite(key, payload, opt);
                    await UniTask.RunOnThreadPool(() =>
                    {
                        ct.ThrowIfCancellationRequested();
                        WriteInOrder(order, sequence, write);
                    }, cancellationToken: ct);
                    return true;
                }
#endif
                // shortcut: a backend that writes in the background itself can still finish after a later Save, order its writes there if one is added
                if (!IsSuperseded(order, sequence))
                {
                    await backend.WriteBytesAsync(key, payload, opt, ct);
                    lock (order) order.Written = Math.Max(order.Written, sequence);
                }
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
            var backend = ResolveBackend(opt.Location);
            WriteInOrder(GetWriteOrder(key, opt), Interlocked.Increment(ref _writeSequence), () => backend.Delete(key, opt));
        }

        public void DeleteAll(StorageOptions? options = null)
        {
            var opt = NormalizeOptionsForPlatform(options ?? DefaultOptions);
            long sequence = Interlocked.Increment(ref _writeSequence);
            string scope = GetScopeKey(opt);
            foreach (var kv in _writeOrders)
            {
                if (!kv.Key.StartsWith(scope, StringComparison.Ordinal)) continue;
                lock (kv.Value) kv.Value.Written = Math.Max(kv.Value.Written, sequence);
            }
            ResolveBackend(opt.Location).DeleteAll(opt);
        }

        public string[] ListKeys(StorageOptions? options = null)
        {
            var opt = NormalizeOptionsForPlatform(options ?? DefaultOptions);
            return ResolveBackend(opt.Location).ListKeys(opt);
        }

        /// <summary>
        /// Removes the encryption and/or compression layer from a raw save payload using this service's own key.
        /// Lets tooling (save browser) read a save while the game runs without being handed the passphrase.
        /// Throws when the payload cannot be decrypted or decompressed.
        /// </summary>
        public byte[] DecodePayload(byte[] payload, bool encrypted, bool compressed)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            byte[] bytes = payload;
            if (encrypted) bytes = _encryptor.Decrypt(bytes);
            if (compressed) bytes = _compressor.Decompress(bytes);
            return bytes;
        }

        /// <summary>Inverse of <see cref="DecodePayload"/>: compresses and/or encrypts plain bytes with this service's own key.</summary>
        public byte[] EncodePayload(byte[] plainBytes, bool encrypt, bool compress)
        {
            if (plainBytes == null) throw new ArgumentNullException(nameof(plainBytes));
            byte[] bytes = plainBytes;
            if (compress) bytes = _compressor.Compress(bytes);
            if (encrypt) bytes = _encryptor.Encrypt(bytes);
            return bytes;
        }

        /// <summary>True when this service was created with a real encryptor (a passphrase was supplied).</summary>
        public bool HasEncryptionKey => !(_encryptor is NoOpEncryptor);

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
                var backend = ResolveBackend(opt.Location);
                WriteInOrder(GetWriteOrder(key, opt), Interlocked.Increment(ref _writeSequence), () => backend.WriteBytes(key, rawBytes, opt));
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

        private static string GetScopeKey(StorageOptions opt) => $"{opt.Location}|{opt.SubFolder}|{opt.CustomRootPath}|";

        private WriteOrder GetWriteOrder(string key, StorageOptions opt) =>
            _writeOrders.GetOrAdd($"{GetScopeKey(opt)}{key}|{opt.Format}|{opt.Encrypt || opt.Compress}", _ => new WriteOrder());

        /// <summary>
        /// Runs a write or delete unless a later one for the same save already finished. Without this a slow SaveAsync
        /// overwrites the Save made after it (autosave in flight while the app pauses).
        /// </summary>
        private static void WriteInOrder(WriteOrder order, long sequence, Action write)
        {
            lock (order)
            {
                if (sequence < order.Written) return;
                write();
                order.Written = sequence;
            }
        }

        private static bool IsSuperseded(WriteOrder order, long sequence)
        {
            lock (order) return sequence < order.Written;
        }

        private void ReportMissingKey(string key, StorageOptions opt)
        {
            if (!opt.Encrypt || HasEncryptionKey || _reportedMissingKey) return;
            _reportedMissingKey = true;
            _log?.Error($"'{key}' asks for encryption but no save key is set, so saves are written UNENCRYPTED. " +
                        "Register an ISaveKeyProvider or pass a passphrase to StorageModuleInstaller.", "Storage");
        }

        private byte[] ApplyPostSerializePipeline(byte[] bytes, StorageOptions opt)
        {
            if (opt.Compress) bytes = _compressor.Compress(bytes);
            if (opt.Encrypt) bytes = _encryptor.Encrypt(bytes);
            return bytes;
        }

        private byte[] ApplyPreDeserializePipeline(byte[] payload, StorageOptions opt)
        {
            if (!opt.Encrypt)
                return opt.Compress ? _compressor.Decompress(payload) : payload;

            try
            {
                byte[] bytes = _encryptor.Decrypt(payload);
                return opt.Compress ? _compressor.Decompress(bytes) : bytes;
            }
            catch (Exception) when (_migratePlaintextSaves && !AesEncryptor.HasHeader(payload))
            {
                // Written before the game had a save key. The next save encrypts it.
                return opt.Compress ? _compressor.Decompress(payload) : payload;
            }
        }

        private bool TryDeserializeAndMigrate<T>(byte[] plainBytes, StorageOptions opt, out T data)
        {
            // Json.NET reads an empty file as null without an error, which would skip the backup.
            if (plainBytes.Length == 0 && typeof(T) != typeof(byte[])
                && (opt.Format == StorageFormat.Json || opt.Format == StorageFormat.Xml || opt.Format == StorageFormat.Binary))
                throw new InvalidDataException("The save is empty.");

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
}
