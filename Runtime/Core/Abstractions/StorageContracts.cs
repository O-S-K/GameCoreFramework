using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Abstractions
{
    // ===========================
    // 4. STORAGE (SAVE / LOAD)
    // ===========================
    public enum StorageFormat : byte
    {
        Json = 0,
        Xml = 1,
        RawText = 2,
        Binary = 3
    }

    public enum StorageLocation : byte
    {
        PersistentData = 0,
        TemporaryCache = 1,
        StreamingAssets = 2,
        DataPath = 3,
        CustomPath = 4,
        PlayerPrefs = 5
    }

    public struct StorageOptions
    {
        public StorageFormat Format;
        public StorageLocation Location;
        public string SubFolder;
        public string CustomRootPath;
        public bool Encrypt;
        public bool Compress;
        public bool KeepBackup;

        public static StorageOptions Default => new()
        {
            Format = StorageFormat.Json,
            Location = StorageLocation.PersistentData,
            SubFolder = "Saves",
            Encrypt = false,
            Compress = false,
            KeepBackup = true
        };

        public static StorageOptions Secure(string subFolder = "Saves", bool compress = true) => new()
        {
            Format = StorageFormat.Json,
            Location = StorageLocation.PersistentData,
            SubFolder = subFolder,
            Encrypt = true,
            Compress = compress,
            KeepBackup = true
        };

        public static StorageOptions Prefs(bool encrypt = false) => new()
        {
            Format = StorageFormat.Json,
            Location = StorageLocation.PlayerPrefs,
            Encrypt = encrypt,
            Compress = false,
            KeepBackup = false
        };

        public static StorageOptions Cache(string subFolder = "Cache", bool compress = false) => new()
        {
            Format = StorageFormat.Json,
            Location = StorageLocation.TemporaryCache,
            SubFolder = subFolder,
            Encrypt = false,
            Compress = compress,
            KeepBackup = false
        };

        public static StorageOptions Slot(int slotIndex, bool encrypt = true, bool compress = true) => new()
        {
            Format = StorageFormat.Json,
            Location = StorageLocation.PersistentData,
            SubFolder = $"Slot_{slotIndex}",
            Encrypt = encrypt,
            Compress = compress,
            KeepBackup = true
        };

        public static StorageOptions Custom(string customRootPath, StorageFormat format = StorageFormat.Json, bool encrypt = false) => new()
        {
            Format = format,
            Location = StorageLocation.CustomPath,
            CustomRootPath = customRootPath,
            Encrypt = encrypt,
            Compress = false,
            KeepBackup = true
        };
    }

    public interface ISerializer
    {
        StorageFormat Format { get; }
        byte[] Serialize<T>(T data);
        T Deserialize<T>(byte[] bytes);
    }

    public interface ICompressor
    {
        byte[] Compress(byte[] rawBytes);
        byte[] Decompress(byte[] compressedBytes);
    }

    public interface IEncryptor
    {
        byte[] Encrypt(byte[] plainBytes);
        byte[] Decrypt(byte[] cipherBytes);
    }

    /// <summary>
    /// Supplies the save-encryption passphrase at runtime so it never has to be serialized into a scene or prefab.
    /// Register an implementation in the container (e.g. one that assembles the key from code constants, or reads the
    /// Android Keystore / iOS Keychain); StorageModuleInstaller prefers it over any passphrase passed to its constructor.
    /// </summary>
    public interface ISaveKeyProvider
    {
        string GetSaveKey();
    }

    public interface IStorageBackend
    {
        bool Supports(StorageLocation location);
        void WriteBytes(string key, byte[] data, StorageOptions options);
        byte[] ReadBytes(string key, StorageOptions options);
        UniTask WriteBytesAsync(string key, byte[] data, StorageOptions options, CancellationToken ct = default);
        UniTask<byte[]> ReadBytesAsync(string key, StorageOptions options, CancellationToken ct = default);
        bool Exists(string key, StorageOptions options);
        void Delete(string key, StorageOptions options);
        void DeleteAll(StorageOptions options);
        string[] ListKeys(StorageOptions options);
        void CleanupTempFiles(StorageOptions options);
    }

    public interface IVersionedData
    {
        int SchemaVersion { get; set; }
    }

    public interface IStorageService
    {
        StorageOptions DefaultOptions { get; set; }
        void RegisterSerializer(ISerializer serializer);
        void RegisterBackend(IStorageBackend backend);

        bool Save<T>(string key, T data, StorageOptions? options = null);
        T Load<T>(string key, T defaultValue = default, StorageOptions? options = null);
        bool TryLoad<T>(string key, out T data, StorageOptions? options = null);

        UniTask<bool> SaveAsync<T>(string key, T data, StorageOptions? options = null, CancellationToken ct = default);
        UniTask<T> LoadAsync<T>(string key, T defaultValue = default, StorageOptions? options = null, CancellationToken ct = default);
        UniTask<(bool found, T data)> TryLoadAsync<T>(string key, StorageOptions? options = null, CancellationToken ct = default);

        bool Exists(string key, StorageOptions? options = null);
        void Delete(string key, StorageOptions? options = null);
        void DeleteAll(StorageOptions? options = null);
        string[] ListKeys(StorageOptions? options = null);

        /// <summary>Export raw stored bytes (already compressed/encrypted if enabled) for Cloud Save upload (e.g. Cloudflare Workers / PlayFab).</summary>
        byte[] ExportRawBytes(string key, StorageOptions? options = null);
        /// <summary>Import raw bytes downloaded from Cloud Save directly into local storage.</summary>
        bool ImportRawBytes(string key, byte[] rawBytes, StorageOptions? options = null);
    }

    public interface IAutoSaveService : IDisposable
    {
        /// <summary>Registers a reusable save source once so subsequent <see cref="MarkDirty(string, float?)"/> calls allocate 0 bytes.</summary>
        void RegisterSource<T>(string key, Func<T> dataSnapshotProvider, StorageOptions? options = null, float defaultDebounceSeconds = 1.5f);
        /// <summary>Zero-GC dirty trigger for a source previously registered via <see cref="RegisterSource{T}"/>.</summary>
        void MarkDirty(string key, float? debounceSeconds = null);
        void MarkDirty<T>(string key, Func<T> dataSnapshotProvider, StorageOptions? options = null, float debounceSeconds = 1.5f);
        UniTask FlushAllAsync(CancellationToken ct = default);
        void FlushAllImmediate();
    }
}
