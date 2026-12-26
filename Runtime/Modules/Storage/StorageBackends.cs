using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;
using UnityEngine.Networking;

namespace GameCore.Storage
{
    /// <summary>
    /// Thread-safe file-system backend supporting PersistentData, TemporaryCache, StreamingAssets (including Android/WebGL via UnityWebRequest),
    /// DataPath, and CustomPath. Uses per-path locks, unique atomic .tmp swaps, .bak backup fallback, and .corrupt preservation.
    /// </summary>
    public sealed class LocalFileBackend : IStorageBackend
    {
        private static readonly ConcurrentDictionary<string, object> s_PathLocks = new(StringComparer.OrdinalIgnoreCase);
        private readonly ILogService _log;

        public LocalFileBackend(ILogService log = null) => _log = log;

        public bool Supports(StorageLocation location) =>
            location == StorageLocation.PersistentData
            || location == StorageLocation.TemporaryCache
            || location == StorageLocation.StreamingAssets
            || location == StorageLocation.DataPath
            || location == StorageLocation.CustomPath;

        public void WriteBytes(string key, byte[] data, StorageOptions options)
        {
            string dir = ResolveDirectory(options);
            string path = ResolveFilePath(dir, key, options);
            WriteAtomicLocked(dir, path, data, options.KeepBackup);
        }

        /// <summary>Resolves the path now (Unity paths are main-thread only) and returns the write, which may run on any thread.</summary>
        internal Action PrepareWrite(string key, byte[] data, StorageOptions options)
        {
            string dir = ResolveDirectory(options);
            string path = ResolveFilePath(dir, key, options);
            return () => WriteAtomicLocked(dir, path, data, options.KeepBackup);
        }

        public byte[] ReadBytes(string key, StorageOptions options)
        {
            string dir = ResolveDirectory(options);
            string path = ResolveFilePath(dir, key, options);
            string bakPath = path + ".bak";

            lock (GetLock(path))
            {
                if (File.Exists(path))
                    return File.ReadAllBytes(path);

                if (options.KeepBackup && File.Exists(bakPath))
                {
                    _log?.Warn($"[LocalFileBackend] Primary file missing for '{key}', recovering from backup.");
                    return File.ReadAllBytes(bakPath);
                }
            }

            return null;
        }

        public async UniTask WriteBytesAsync(string key, byte[] data, StorageOptions options, CancellationToken ct = default)
        {
            string dir = ResolveDirectory(options);
            string path = ResolveFilePath(dir, key, options);

#if UNITY_WEBGL
            ct.ThrowIfCancellationRequested();
            WriteAtomicLocked(dir, path, data, options.KeepBackup);
            await UniTask.Yield(ct);
#else
            await UniTask.RunOnThreadPool(() =>
            {
                ct.ThrowIfCancellationRequested();
                WriteAtomicLocked(dir, path, data, options.KeepBackup);
            }, cancellationToken: ct);
#endif
        }

        public async UniTask<byte[]> ReadBytesAsync(string key, StorageOptions options, CancellationToken ct = default)
        {
            string dir = ResolveDirectory(options);
            string path = ResolveFilePath(dir, key, options);

            // On Android (jar:file://) and WebGL (http/https), StreamingAssets cannot be read with System.IO.File!
            if (options.Location == StorageLocation.StreamingAssets && RequiresWebRequestForPath(path))
            {
                return await ReadViaUnityWebRequestAsync(path, ct);
            }

            string bakPath = path + ".bak";

#if UNITY_WEBGL
            ct.ThrowIfCancellationRequested();
            await UniTask.Yield(ct);
            return ReadWithBackupLocked(path, bakPath, options.KeepBackup);
#else
            return await UniTask.RunOnThreadPool(() =>
            {
                ct.ThrowIfCancellationRequested();
                return ReadWithBackupLocked(path, bakPath, options.KeepBackup);
            }, cancellationToken: ct);
#endif
        }

        public bool Exists(string key, StorageOptions options)
        {
            string path = ResolveFilePath(ResolveDirectory(options), key, options);
            lock (GetLock(path))
                return File.Exists(path) || (options.KeepBackup && File.Exists(path + ".bak"));
        }

        public void Delete(string key, StorageOptions options)
        {
            string path = ResolveFilePath(ResolveDirectory(options), key, options);
            lock (GetLock(path))
            {
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
                if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp");
            }
        }

        public void DeleteAll(StorageOptions options)
        {
            try
            {
                string dir = ResolveDirectory(options);
                if (!Directory.Exists(dir)) return;

                foreach (var file in Directory.GetFiles(dir))
                {
                    lock (GetLock(file))
                    {
                        if (File.Exists(file))
                            File.Delete(file);
                    }
                }
            }
            catch (Exception ex)
            {
                _log?.Warn($"[LocalFileBackend] DeleteAll failed: {ex.Message}");
            }
        }

        public string[] ListKeys(StorageOptions options)
        {
            string dir = ResolveDirectory(options);
            if (!Directory.Exists(dir)) return Array.Empty<string>();

            string ext = GetExtension(options);
            var files = Directory.GetFiles(dir, "*" + ext);
            var keys = new string[files.Length];
            for (int i = 0; i < files.Length; i++)
                keys[i] = Path.GetFileNameWithoutExtension(files[i]);
            return keys;
        }

        public void CleanupTempFiles(StorageOptions options)
        {
            try
            {
                string dir = ResolveDirectory(options);
                if (!Directory.Exists(dir)) return;

                foreach (var tmp in Directory.GetFiles(dir, "*.tmp"))
                    File.Delete(tmp);
            }
            catch (Exception ex)
            {
                _log?.Warn($"[LocalFileBackend] CleanupTempFiles failed: {ex.Message}");
            }
        }

        public void PreserveCorrupt(string key, StorageOptions options)
        {
            try
            {
                string path = ResolveFilePath(ResolveDirectory(options), key, options);
                lock (GetLock(path))
                {
                    if (File.Exists(path))
                        File.Copy(path, path + ".corrupt", overwrite: true);
                }
            }
            catch (Exception ex)
            {
                _log?.Warn($"[LocalFileBackend] Could not preserve corrupt file '{key}': {ex.Message}");
            }
        }

        public byte[] ReadBackupOnly(string key, StorageOptions options)
        {
            string path = ResolveFilePath(ResolveDirectory(options), key, options);
            string bakPath = path + ".bak";
            lock (GetLock(path))
                return File.Exists(bakPath) ? File.ReadAllBytes(bakPath) : null;
        }

        private static object GetLock(string path) => s_PathLocks.GetOrAdd(path, _ => new object());

        private static void WriteAtomicLocked(string dir, string path, byte[] data, bool keepBackup)
        {
            string bakPath = path + ".bak";
            string tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";

            lock (GetLock(path))
            {
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(tmpPath, data);

                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(tmpPath, path, keepBackup ? bakPath : null);
                    }
                    catch
                    {
                        // Safe fallback for platforms/filesystems where File.Replace isn't supported
                        if (keepBackup)
                            File.Copy(path, bakPath, overwrite: true);
                        File.Delete(path);
                        File.Move(tmpPath, path);
                    }
                }
                else
                {
                    File.Move(tmpPath, path);
                }
            }
        }

        private static byte[] ReadWithBackupLocked(string path, string bakPath, bool keepBackup)
        {
            lock (GetLock(path))
            {
                if (File.Exists(path)) return File.ReadAllBytes(path);
                if (keepBackup && File.Exists(bakPath)) return File.ReadAllBytes(bakPath);
                return null;
            }
        }

        private static bool RequiresWebRequestForPath(string path)
        {
#if (UNITY_ANDROID || UNITY_WEBGL) && !UNITY_EDITOR
            return true;
#else
            return path.Contains("://");
#endif
        }

        private static async UniTask<byte[]> ReadViaUnityWebRequestAsync(string path, CancellationToken ct)
        {
            string uri = path.Contains("://") ? path : new Uri(path).AbsoluteUri;
            using var req = UnityWebRequest.Get(uri);
            var op = req.SendWebRequest();
            while (!op.isDone)
            {
                ct.ThrowIfCancellationRequested();
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }

            return req.result == UnityWebRequest.Result.Success ? req.downloadHandler.data : null;
        }

        private static string ResolveDirectory(StorageOptions options)
        {
            string root = options.Location switch
            {
                StorageLocation.PersistentData => Application.persistentDataPath,
                StorageLocation.TemporaryCache => Application.temporaryCachePath,
                StorageLocation.StreamingAssets => Application.streamingAssetsPath,
                StorageLocation.DataPath => Application.dataPath,
                StorageLocation.CustomPath => string.IsNullOrEmpty(options.CustomRootPath)
                    ? Application.persistentDataPath
                    : options.CustomRootPath,
                _ => Application.persistentDataPath
            };

            return string.IsNullOrWhiteSpace(options.SubFolder)
                ? root
                : Path.Combine(root, options.SubFolder);
        }

        private static string ResolveFilePath(string dir, string key, StorageOptions options)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new ArgumentException("Storage key must not be empty.", nameof(key));

            foreach (char invalid in Path.GetInvalidFileNameChars())
                key = key.Replace(invalid, '_');

            return Path.HasExtension(key)
                ? Path.Combine(dir, key)
                : Path.Combine(dir, key + GetExtension(options));
        }

        private static string GetExtension(StorageOptions options)
        {
            if (options.Encrypt || options.Compress) return ".dat";
            return options.Format switch
            {
                StorageFormat.Json => ".json",
                StorageFormat.Xml => ".xml",
                StorageFormat.RawText => ".txt",
                _ => ".bin"
            };
        }
    }

    /// <summary>
    /// Cross-platform PlayerPrefs backend (works on Mobile, Desktop, and WebGL IndexedDB).
    /// Stores bytes as Base64 and maintains a lightweight per-subfolder key index so ListKeys & DeleteAll work everywhere.
    /// </summary>
    public sealed class PlayerPrefsBackend : IStorageBackend
    {
        private const string IndexPrefix = "__gc_prefs_idx__";

        public bool Supports(StorageLocation location) => location == StorageLocation.PlayerPrefs;

        public void WriteBytes(string key, byte[] data, StorageOptions options)
        {
            string prefKey = BuildKey(key, options);
            PlayerPrefs.SetString(prefKey, Convert.ToBase64String(data));
            AddKeyToIndex(key, options);
            PlayerPrefs.Save();
        }

        public byte[] ReadBytes(string key, StorageOptions options)
        {
            string prefKey = BuildKey(key, options);
            if (!PlayerPrefs.HasKey(prefKey)) return null;
            string encoded = PlayerPrefs.GetString(prefKey, string.Empty);
            return string.IsNullOrEmpty(encoded) ? null : Convert.FromBase64String(encoded);
        }

        public UniTask WriteBytesAsync(string key, byte[] data, StorageOptions options, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            WriteBytes(key, data, options);
            return UniTask.CompletedTask;
        }

        public UniTask<byte[]> ReadBytesAsync(string key, StorageOptions options, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return UniTask.FromResult(ReadBytes(key, options));
        }

        public bool Exists(string key, StorageOptions options) => PlayerPrefs.HasKey(BuildKey(key, options));

        public void Delete(string key, StorageOptions options)
        {
            string prefKey = BuildKey(key, options);
            if (PlayerPrefs.HasKey(prefKey))
                PlayerPrefs.DeleteKey(prefKey);
            RemoveKeyFromIndex(key, options);
            PlayerPrefs.Save();
        }

        public void DeleteAll(StorageOptions options)
        {
            var keys = ListKeys(options);
            for (int i = 0; i < keys.Length; i++)
                PlayerPrefs.DeleteKey(BuildKey(keys[i], options));
            PlayerPrefs.DeleteKey(GetIndexKey(options));
            PlayerPrefs.Save();
        }

        public string[] ListKeys(StorageOptions options)
        {
            string raw = PlayerPrefs.GetString(GetIndexKey(options), string.Empty);
            if (string.IsNullOrEmpty(raw)) return Array.Empty<string>();
            return raw.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        public void CleanupTempFiles(StorageOptions options) { }

        private static string GetIndexKey(StorageOptions options)
        {
            return string.IsNullOrWhiteSpace(options.SubFolder)
                ? IndexPrefix
                : $"{IndexPrefix}{options.SubFolder}";
        }

        private static void AddKeyToIndex(string key, StorageOptions options)
        {
            string idxKey = GetIndexKey(options);
            var set = new HashSet<string>(PlayerPrefs.GetString(idxKey, string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries));
            if (set.Add(key))
                PlayerPrefs.SetString(idxKey, string.Join("\n", set));
        }

        private static void RemoveKeyFromIndex(string key, StorageOptions options)
        {
            string idxKey = GetIndexKey(options);
            var set = new HashSet<string>(PlayerPrefs.GetString(idxKey, string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries));
            if (set.Remove(key))
            {
                if (set.Count == 0) PlayerPrefs.DeleteKey(idxKey);
                else PlayerPrefs.SetString(idxKey, string.Join("\n", set));
            }
        }

        private static string BuildKey(string key, StorageOptions options)
        {
            return string.IsNullOrWhiteSpace(options.SubFolder)
                ? key
                : $"{options.SubFolder}/{key}";
        }
    }
}
