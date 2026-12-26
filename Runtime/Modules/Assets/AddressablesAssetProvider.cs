#if GAMECORE_ADDRESSABLES
using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace GameCore.Assets
{
    /// <summary>
    /// Production Addressables-backed IAssetProvider featuring:
    /// - Preserved single-flight deduplication (concurrent LoadAsync calls safely share 1 Addressables operation)
    /// - Reference-counted asset cache with safe deferred release on mid-load cancellation
    /// - Orphan-safe InstantiateAsync cancellation (releases late-arriving instances via op.Completed)
    /// - ExistsAsync, GetDownloadSizeAsync, DownloadDependenciesAsync, LoadSync, TryGetCached, ReleasePreloaded, and CreateScope
    /// </summary>
    public sealed class AddressablesAssetProvider : IAssetProvider
    {
        private sealed class CacheEntry
        {
            public string CacheKey;
            public AsyncOperationHandle Handle;
            public UnityEngine.Object Asset;
            public int RefCount;
            public bool PendingRelease;
            public bool IsLoading;
            public readonly List<UniTaskCompletionSource<UnityEngine.Object>> Waiters = new(2);
        }

        private readonly Dictionary<string, CacheEntry> _cache = new(64);
        private readonly HashSet<GameObject> _activeInstances = new();
        private readonly List<IDisposable> _preloadedHandles = new(16);
        private readonly ILogService _log;

        public int CachedAssetCount => _cache.Count;

        public AddressablesAssetProvider(ILogService log = null) => _log = log;

        public async UniTask<AssetHandle<T>> LoadAsync<T>(string key, CancellationToken ct = default)
            where T : UnityEngine.Object
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("Asset key must not be null or empty.", nameof(key));

            string cacheKey = BuildCacheKey<T>(key);
            bool startLoad = false;
            if (!_cache.TryGetValue(cacheKey, out var entry))
            {
                entry = new CacheEntry { CacheKey = cacheKey, IsLoading = true };
                _cache[cacheKey] = entry;
                startLoad = true;
            }

            // Increment ref-count upfront so concurrent callers don't trigger premature release
            entry.RefCount++;
            entry.PendingRelease = false;
            try
            {
                UnityEngine.Object loaded;
                if (entry.Asset != null)
                {
                    loaded = entry.Asset;
                }
                else if (entry.IsLoading)
                {
                    var waiter = new UniTaskCompletionSource<UnityEngine.Object>();
                    entry.Waiters.Add(waiter);
                    if (startLoad)
                        LoadInternalAsync<T>(key, entry).Forget();
                    loaded = await waiter.Task.AttachExternalCancellation(ct);
                }
                else
                {
                    loaded = null;
                }

                if (loaded is T typed)
                {
                    return CreateRefHandle<T>(entry, typed);
                }

                ReleaseCacheEntry(entry);
                return default;
            }
            catch
            {
                ReleaseCacheEntry(entry);
                throw;
            }
        }

        public AssetHandle<T> LoadSync<T>(string key) where T : UnityEngine.Object
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("Asset key must not be null or empty.", nameof(key));

            string cacheKey = BuildCacheKey<T>(key);
            if (_cache.TryGetValue(cacheKey, out var existing))
            {
                if (existing.Asset is T cachedTyped)
                {
                    existing.RefCount++;
                    existing.PendingRelease = false;
                    return CreateRefHandle<T>(existing, cachedTyped);
                }

                if (existing.Handle.IsValid())
                {
                    var waited = existing.Handle.WaitForCompletion();
                    if (existing.Handle.Status == AsyncOperationStatus.Succeeded && waited is T waitedTyped)
                    {
                        existing.Asset = waitedTyped;
                        existing.RefCount++;
                        existing.PendingRelease = false;
                        return CreateRefHandle<T>(existing, waitedTyped);
                    }
                }
            }

            try
            {
                var op = Addressables.LoadAssetAsync<T>(key);
                var asset = op.WaitForCompletion();
                if (op.Status == AsyncOperationStatus.Succeeded && asset != null)
                {
                    var entry = new CacheEntry
                    {
                        CacheKey = cacheKey,
                        Handle = op,
                        Asset = asset,
                        RefCount = 1
                    };
                    _cache[cacheKey] = entry;
                    return CreateRefHandle<T>(entry, asset);
                }

                if (op.IsValid()) Addressables.Release(op);
                _log?.Warn($"Sync Addressables load failed for '{key}' as {typeof(T).Name}.", "Assets");
                return default;
            }
            catch (Exception ex)
            {
                _log?.Error($"Sync Addressables load error for '{key}': {ex}", "Assets");
                return default;
            }
        }

        public bool TryGetCached<T>(string key, out T asset) where T : UnityEngine.Object
        {
            asset = null;
            if (string.IsNullOrEmpty(key)) return false;

            string cacheKey = BuildCacheKey<T>(key);
            if (_cache.TryGetValue(cacheKey, out var entry) && entry.Asset is T typed)
            {
                asset = typed;
                return true;
            }
            return false;
        }

        public async UniTask<bool> ExistsAsync(string key, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(key)) return false;
            var locOp = Addressables.LoadResourceLocationsAsync(key);
            try
            {
                var locations = await AwaitHandleAsync(locOp, ct);
                return locOp.Status == AsyncOperationStatus.Succeeded && locations != null && locations.Count > 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log?.Warn($"ExistsAsync check failed for '{key}': {ex.Message}", "Assets");
                return false;
            }
            finally
            {
                if (locOp.IsValid())
                    Addressables.Release(locOp);
            }
        }

        public async UniTask<IReadOnlyList<AssetHandle<T>>> LoadByLabelAsync<T>(string label, CancellationToken ct = default)
            where T : UnityEngine.Object
        {
            if (string.IsNullOrEmpty(label))
                return Array.Empty<AssetHandle<T>>();

            AsyncOperationHandle<IList<T>> op = default;
            try
            {
                op = Addressables.LoadAssetsAsync<T>(label, null);
                var list = await AwaitHandleAsync(op, ct);
                if (op.Status != AsyncOperationStatus.Succeeded || list == null || list.Count == 0)
                {
                    if (op.IsValid()) Addressables.Release(op);
                    return Array.Empty<AssetHandle<T>>();
                }

                int remaining = list.Count;
                var handles = new List<AssetHandle<T>>(list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    int released = 0;
                    var capturedOp = op;
                    handles.Add(new AssetHandle<T>(list[i], () =>
                    {
                        if (Interlocked.Exchange(ref released, 1) == 0 && Interlocked.Decrement(ref remaining) == 0 && capturedOp.IsValid())
                            Addressables.Release(capturedOp);
                    }));
                }

                return handles;
            }
            catch (OperationCanceledException)
            {
                ReleaseHandleSafely(op);
                throw;
            }
            catch (Exception ex)
            {
                _log?.Warn($"LoadByLabelAsync failed for label '{label}': {ex.Message}", "Assets");
                ReleaseHandleSafely(op);
                return Array.Empty<AssetHandle<T>>();
            }
        }

        public async UniTask PreloadAsync<T>(IEnumerable<string> keys, CancellationToken ct = default)
            where T : UnityEngine.Object
        {
            if (keys == null) return;
            var tasks = new List<UniTask<AssetHandle<T>>>();
            foreach (var key in keys)
            {
                if (!string.IsNullOrEmpty(key))
                    tasks.Add(LoadAsync<T>(key, ct));
            }

            if (tasks.Count == 0) return;

            var results = await UniTask.WhenAll(tasks);
            for (int i = 0; i < results.Length; i++)
            {
                if (results[i].IsValid)
                    _preloadedHandles.Add(results[i]);
            }
        }

        public void ReleasePreloaded()
        {
            for (int i = _preloadedHandles.Count - 1; i >= 0; i--)
                _preloadedHandles[i].Dispose();
            _preloadedHandles.Clear();
        }

        public async UniTask<long> GetDownloadSizeAsync(string keyOrLabel, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(keyOrLabel)) return 0L;
            try
            {
                return await FetchDownloadSizeAsync(keyOrLabel, ct);
            }
            catch (Exception ex) when (ex is InvalidKeyException || ex.InnerException is InvalidKeyException) // wrapped while Addressables is still starting
            {
                _log?.Warn($"GetDownloadSizeAsync: '{keyOrLabel}' is not in the catalog: {ex.Message}", "Assets");
                return 0L;
            }
        }

        private static async UniTask<long> FetchDownloadSizeAsync(string keyOrLabel, CancellationToken ct)
        {
            var sizeOp = Addressables.GetDownloadSizeAsync(keyOrLabel);
            try
            {
                long size = await AwaitHandleAsync(sizeOp, ct);
                ThrowIfFailed(sizeOp);
                return Math.Max(0L, size);
            }
            finally
            {
                if (sizeOp.IsValid())
                    Addressables.Release(sizeOp);
            }
        }

        public async UniTask DownloadDependenciesAsync(string keyOrLabel, IProgress<float> progress = null, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(keyOrLabel)) return;
            long size = await FetchDownloadSizeAsync(keyOrLabel, ct);
            if (size <= 0)
            {
                progress?.Report(1f);
                return;
            }

            var downloadOp = Addressables.DownloadDependenciesAsync(keyOrLabel, autoReleaseHandle: false);
            try
            {
                await AwaitHandleAsync(downloadOp, progress, ct);
                ThrowIfFailed(downloadOp);
                progress?.Report(1f);
            }
            finally
            {
                if (downloadOp.IsValid())
                    Addressables.Release(downloadOp);
            }
        }

        public async UniTask<int> UpdateCatalogsAsync(CancellationToken ct = default)
        {
            var checkOp = Addressables.CheckForCatalogUpdates(autoReleaseHandle: false);
            List<string> catalogsToUpdate;
            try
            {
                catalogsToUpdate = await AwaitHandleAsync(checkOp, ct);
                ThrowIfFailed(checkOp);
            }
            catch (OperationCanceledException)
            {
                ReleaseHandleSafely(checkOp);
                throw;
            }
            catch (Exception ex)
            {
                _log?.Warn($"CheckForCatalogUpdates failed: {ex.Message}", "Assets");
                ReleaseHandleSafely(checkOp);
                return 0;
            }
            finally
            {
                if (checkOp.IsValid() && checkOp.IsDone)
                    Addressables.Release(checkOp);
            }

            if (catalogsToUpdate == null || catalogsToUpdate.Count == 0)
                return 0;

            var updateOp = Addressables.UpdateCatalogs(catalogsToUpdate, autoReleaseHandle: false);
            try
            {
                var updated = await AwaitHandleAsync(updateOp, ct);
                ThrowIfFailed(updateOp);
                return updated?.Count ?? catalogsToUpdate.Count;
            }
            catch (OperationCanceledException)
            {
                ReleaseHandleSafely(updateOp);
                throw;
            }
            catch (Exception ex)
            {
                _log?.Warn($"UpdateCatalogs failed: {ex.Message}", "Assets");
                ReleaseHandleSafely(updateOp);
                return 0;
            }
            finally
            {
                if (updateOp.IsValid() && updateOp.IsDone)
                    Addressables.Release(updateOp);
            }
        }

        public UniTask<GameObject> InstantiateAsync(string key, Transform parent = null, CancellationToken ct = default)
        {
            return InstantiateInternalAsync(key, hasPosRot: false, Vector3.zero, Quaternion.identity, parent, ct);
        }

        public UniTask<GameObject> InstantiateAsync(string key, Vector3 position, Quaternion rotation, Transform parent = null, CancellationToken ct = default)
        {
            return InstantiateInternalAsync(key, hasPosRot: true, position, rotation, parent, ct);
        }

        public async UniTask<TComponent> InstantiateAsync<TComponent>(string key, Transform parent = null, CancellationToken ct = default)
            where TComponent : Component
        {
            var go = await InstantiateAsync(key, parent, ct);
            return ExtractComponentOrRelease<TComponent>(go, key);
        }

        public async UniTask<TComponent> InstantiateAsync<TComponent>(string key, Vector3 position, Quaternion rotation, Transform parent = null, CancellationToken ct = default)
            where TComponent : Component
        {
            var go = await InstantiateAsync(key, position, rotation, parent, ct);
            return ExtractComponentOrRelease<TComponent>(go, key);
        }

        public void ReleaseInstance(GameObject instance)
        {
            if (instance == null) return;
            _activeInstances.Remove(instance);
            Addressables.ReleaseInstance(instance);
        }

        public IAssetScope CreateScope() => new ScopedAssetLoader(this);

        public void Dispose()
        {
            ReleasePreloaded();

            foreach (var instance in _activeInstances)
            {
                if (instance != null)
                    Addressables.ReleaseInstance(instance);
            }
            _activeInstances.Clear();

            foreach (var entry in _cache.Values)
            {
                if (entry.Handle.IsValid())
                    Addressables.Release(entry.Handle);
            }
            _cache.Clear();
        }

        private async UniTask<GameObject> InstantiateInternalAsync(
            string key, bool hasPosRot, Vector3 position, Quaternion rotation, Transform parent, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("Asset key must not be null or empty.", nameof(key));

            var op = hasPosRot
                ? Addressables.InstantiateAsync(key, position, rotation, parent)
                : Addressables.InstantiateAsync(key, parent);

            try
            {
                var go = await AwaitHandleAsync(op, ct);
                if (go != null)
                    _activeInstances.Add(go);
                return go;
            }
            catch (OperationCanceledException)
            {
                // Release immediately if already done, or defer release via op.Completed so no orphan GameObject leaks!
                if (op.IsValid())
                {
                    if (op.IsDone)
                    {
                        if (op.Result != null)
                            Addressables.ReleaseInstance(op.Result);
                    }
                    else
                    {
                        op.Completed += completedOp =>
                        {
                            if (completedOp.Result != null)
                                Addressables.ReleaseInstance(completedOp.Result);
                        };
                    }
                }
                throw;
            }
        }

        private TComponent ExtractComponentOrRelease<TComponent>(GameObject go, string key) where TComponent : Component
        {
            if (go == null) return null;
            var comp = go.GetComponent<TComponent>();
            if (comp == null)
            {
                _log?.Error($"Instantiated asset '{key}' is missing component '{typeof(TComponent).Name}'. Releasing instance.", "Assets");
                ReleaseInstance(go);
                return null;
            }
            return comp;
        }

        private async UniTaskVoid LoadInternalAsync<T>(string key, CacheEntry entry)
            where T : UnityEngine.Object
        {
            var op = Addressables.LoadAssetAsync<T>(key);
            entry.Handle = op;

            UnityEngine.Object result = null;
            try
            {
                var asset = await AwaitHandleAsync(op, CancellationToken.None);
                if (entry.PendingRelease || entry.RefCount <= 0)
                {
                    _cache.Remove(entry.CacheKey);
                    if (op.IsValid()) Addressables.Release(op);
                    entry.Asset = null;
                }
                else if (op.Status == AsyncOperationStatus.Succeeded && asset != null)
                {
                    entry.Asset = asset;
                    result = asset;
                }
                else
                {
                    _log?.Error($"Failed to load '{key}' as {typeof(T).Name}.", "Assets");
                }
            }
            catch (Exception ex)
            {
                _log?.Error($"Error loading '{key}': {ex}", "Assets");
            }
            finally
            {
                entry.IsLoading = false;
                if (entry.Waiters.Count > 0)
                {
                    var snapshot = entry.Waiters.ToArray();
                    entry.Waiters.Clear();
                    for (int i = 0; i < snapshot.Length; i++)
                        snapshot[i].TrySetResult(result);
                }
            }
        }

        private AssetHandle<T> CreateRefHandle<T>(CacheEntry entry, T asset) where T : UnityEngine.Object
        {
            int released = 0;
            return new AssetHandle<T>(asset, () =>
            {
                if (Interlocked.Exchange(ref released, 1) == 0)
                    ReleaseCacheEntry(entry);
            });
        }

        private static string BuildCacheKey<T>(string key) => $"{typeof(T).FullName}::{key}";

        private static void ReleaseHandleSafely<T>(AsyncOperationHandle<T> op)
        {
            if (!op.IsValid()) return;
            if (op.IsDone)
                Addressables.Release(op);
            else
                op.Completed += completed => { if (completed.IsValid()) Addressables.Release(completed); };
        }

        private static async UniTask<T> AwaitHandleAsync<T>(AsyncOperationHandle<T> op, CancellationToken ct)
        {
            while (!op.IsDone)
            {
                ct.ThrowIfCancellationRequested();
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }
            return op.Result;
        }

        private static async UniTask AwaitHandleAsync(AsyncOperationHandle op, IProgress<float> progress, CancellationToken ct)
        {
            while (!op.IsDone)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(op.PercentComplete);
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }
        }

        private static void ThrowIfFailed(AsyncOperationHandle op)
        {
            if (op.Status != AsyncOperationStatus.Succeeded)
                throw op.OperationException ?? new InvalidOperationException($"Addressables operation '{op.DebugName}' failed.");
        }

        private void ReleaseCacheEntry(CacheEntry entry)
        {
            entry.RefCount--;
            if (entry.RefCount > 0) return;

            if (entry.Handle.IsValid() && !entry.Handle.IsDone)
            {
                entry.PendingRelease = true;
                return;
            }

            _cache.Remove(entry.CacheKey);
            if (entry.Handle.IsValid())
                Addressables.Release(entry.Handle);
            entry.Asset = null;
        }
    }
}
#endif
