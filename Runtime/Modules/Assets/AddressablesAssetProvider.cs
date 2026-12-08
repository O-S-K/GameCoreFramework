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
            var sizeOp = Addressables.GetDownloadSizeAsync(keyOrLabel);
            try
            {
                long size = await AwaitHandleAsync(sizeOp, ct);
                return sizeOp.Status == AsyncOperationStatus.Succeeded && size > 0 ? size : 0L;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log?.Warn($"GetDownloadSizeAsync failed for '{keyOrLabel}': {ex.Message}", "Assets");
                return 0L;
            }
            finally
            {
                if (sizeOp.IsValid())
                    Addressables.Release(sizeOp);
            }
        }

        public async UniTask DownloadDependenciesAsync(string keyOrLabel, IProgress<float> progress = null, CancellationToken ct = default)
        {
            long size = await GetDownloadSizeAsync(keyOrLabel, ct);
            if (size <= 0)
            {
                progress?.Report(1f);
                return;
            }

            var downloadOp = Addressables.DownloadDependenciesAsync(keyOrLabel, autoReleaseHandle: false);
            try
            {
                await AwaitHandleAsync(downloadOp, progress, ct);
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
            progress?.Report(1f);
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

    public sealed class ResourcesAssetProvider : IAssetProvider
    {
        private readonly Dictionary<string, UnityEngine.Object> _cache = new(32);
        private readonly Dictionary<string, List<UniTaskCompletionSource<UnityEngine.Object>>> _inFlightWaiters = new(16);
        private readonly HashSet<string> _preloadedKeys = new();

        public async UniTask<AssetHandle<T>> LoadAsync<T>(string key, CancellationToken ct = default)
            where T : UnityEngine.Object
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("Asset key must not be null or empty.", nameof(key));

            string cacheKey = $"{typeof(T).FullName}::{key}";
            if (_cache.TryGetValue(cacheKey, out var cached) && cached is T typedCached)
                return new AssetHandle<T>(typedCached, null);

            var waiter = new UniTaskCompletionSource<UnityEngine.Object>();
            bool startLoad = false;
            if (!_inFlightWaiters.TryGetValue(cacheKey, out var waiters))
            {
                waiters = new List<UniTaskCompletionSource<UnityEngine.Object>>(2);
                _inFlightWaiters[cacheKey] = waiters;
                startLoad = true;
            }
            waiters.Add(waiter);

            if (startLoad)
                LoadResourcesInternalAsync<T>(key, cacheKey, waiters).Forget();

            var loaded = await waiter.Task.AttachExternalCancellation(ct);
            return loaded is T typed ? new AssetHandle<T>(typed, null) : default;
        }

        public AssetHandle<T> LoadSync<T>(string key) where T : UnityEngine.Object
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("Asset key must not be null or empty.", nameof(key));

            string cacheKey = $"{typeof(T).FullName}::{key}";
            if (_cache.TryGetValue(cacheKey, out var cached) && cached is T typedCached)
                return new AssetHandle<T>(typedCached, null);

            var asset = Resources.Load<T>(key);
            if (asset != null) _cache[cacheKey] = asset;
            return new AssetHandle<T>(asset, null);
        }

        public bool TryGetCached<T>(string key, out T asset) where T : UnityEngine.Object
        {
            asset = null;
            if (string.IsNullOrEmpty(key)) return false;

            string cacheKey = $"{typeof(T).FullName}::{key}";
            if (_cache.TryGetValue(cacheKey, out var cached) && cached is T typed)
            {
                asset = typed;
                return true;
            }
            return false;
        }

        public UniTask<bool> ExistsAsync(string key, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(key)) return UniTask.FromResult(false);
            var obj = Resources.Load<UnityEngine.Object>(key);
            return UniTask.FromResult(obj != null);
        }

        public UniTask<IReadOnlyList<AssetHandle<T>>> LoadByLabelAsync<T>(string label, CancellationToken ct = default)
            where T : UnityEngine.Object
        {
            if (string.IsNullOrEmpty(label))
                return UniTask.FromResult<IReadOnlyList<AssetHandle<T>>>(Array.Empty<AssetHandle<T>>());

            var all = Resources.LoadAll<T>(label);
            var list = new List<AssetHandle<T>>(all.Length);
            for (int i = 0; i < all.Length; i++)
                list.Add(new AssetHandle<T>(all[i], null));
            return UniTask.FromResult<IReadOnlyList<AssetHandle<T>>>(list);
        }

        public async UniTask PreloadAsync<T>(IEnumerable<string> keys, CancellationToken ct = default)
            where T : UnityEngine.Object
        {
            if (keys == null) return;
            foreach (var key in keys)
            {
                if (string.IsNullOrEmpty(key)) continue;
                var h = await LoadAsync<T>(key, ct);
                if (h.IsValid)
                    _preloadedKeys.Add($"{typeof(T).FullName}::{key}");
            }
        }

        public void ReleasePreloaded()
        {
            foreach (var k in _preloadedKeys)
                _cache.Remove(k);
            _preloadedKeys.Clear();
        }

        public UniTask<long> GetDownloadSizeAsync(string keyOrLabel, CancellationToken ct = default)
            => UniTask.FromResult(0L);

        public UniTask DownloadDependenciesAsync(string keyOrLabel, IProgress<float> progress = null, CancellationToken ct = default)
        {
            progress?.Report(1f);
            return UniTask.CompletedTask;
        }

        public UniTask<int> UpdateCatalogsAsync(CancellationToken ct = default) => UniTask.FromResult(0);

        public async UniTask<GameObject> InstantiateAsync(string key, Transform parent = null, CancellationToken ct = default)
        {
            var handle = await LoadAsync<GameObject>(key, ct);
            ct.ThrowIfCancellationRequested();
            return handle.IsValid ? UnityEngine.Object.Instantiate(handle.Asset, parent) : null;
        }

        public async UniTask<GameObject> InstantiateAsync(string key, Vector3 position, Quaternion rotation, Transform parent = null, CancellationToken ct = default)
        {
            var handle = await LoadAsync<GameObject>(key, ct);
            ct.ThrowIfCancellationRequested();
            return handle.IsValid ? UnityEngine.Object.Instantiate(handle.Asset, position, rotation, parent) : null;
        }

        public async UniTask<TComponent> InstantiateAsync<TComponent>(string key, Transform parent = null, CancellationToken ct = default)
            where TComponent : Component
        {
            var go = await InstantiateAsync(key, parent, ct);
            if (go == null) return null;
            var comp = go.GetComponent<TComponent>();
            if (comp == null) { ReleaseInstance(go); return null; }
            return comp;
        }

        public async UniTask<TComponent> InstantiateAsync<TComponent>(string key, Vector3 position, Quaternion rotation, Transform parent = null, CancellationToken ct = default)
            where TComponent : Component
        {
            var go = await InstantiateAsync(key, position, rotation, parent, ct);
            if (go == null) return null;
            var comp = go.GetComponent<TComponent>();
            if (comp == null) { ReleaseInstance(go); return null; }
            return comp;
        }

        public void ReleaseInstance(GameObject instance)
        {
            if (instance != null)
                UnityEngine.Object.Destroy(instance);
        }

        public IAssetScope CreateScope() => new ScopedAssetLoader(this);

        public void Dispose()
        {
            _preloadedKeys.Clear();
            foreach (var waiters in _inFlightWaiters.Values)
            {
                for (int i = 0; i < waiters.Count; i++)
                    waiters[i].TrySetResult(null);
            }
            _inFlightWaiters.Clear();
            _cache.Clear();
        }

        private async UniTaskVoid LoadResourcesInternalAsync<T>(
            string key, string cacheKey, List<UniTaskCompletionSource<UnityEngine.Object>> waiters)
            where T : UnityEngine.Object
        {
            UnityEngine.Object asset = null;
            try
            {
                var req = Resources.LoadAsync<T>(key);
                await req.ToUniTask();
                asset = req.asset as T;
                if (asset != null) _cache[cacheKey] = asset;
            }
            finally
            {
                _inFlightWaiters.Remove(cacheKey);
                for (int i = 0; i < waiters.Count; i++)
                    waiters[i].TrySetResult(asset);
                waiters.Clear();
            }
        }
    }

    /// <summary>
    /// Scoped asset tracker: bind to a SceneScope, ViewPresenter, or local using-block via Core.Assets.CreateScope()
    /// so every asset loaded is guaranteed to release on Dispose.
    /// </summary>
    public sealed class ScopedAssetLoader : IAssetScope
    {
        private readonly IAssetProvider _provider;
        private readonly List<IDisposable> _handles = new(16);
        private readonly List<GameObject> _instances = new(8);
        private bool _disposed;

        public ScopedAssetLoader(IAssetProvider provider)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        }

        public async UniTask<T> LoadAsync<T>(string key, CancellationToken ct = default) where T : UnityEngine.Object
        {
            var handle = await _provider.LoadAsync<T>(key, ct);
            if (_disposed)
            {
                handle.Dispose();
                return null;
            }

            if (handle.IsValid)
                _handles.Add(handle);
            return handle.Asset;
        }

        public T LoadSync<T>(string key) where T : UnityEngine.Object
        {
            if (_disposed) return null;
            var handle = _provider.LoadSync<T>(key);
            if (handle.IsValid)
                _handles.Add(handle);
            return handle.Asset;
        }

        public async UniTask<GameObject> InstantiateAsync(string key, Transform parent = null, CancellationToken ct = default)
        {
            var go = await _provider.InstantiateAsync(key, parent, ct);
            return TrackInstanceOrRelease(go);
        }

        public async UniTask<GameObject> InstantiateAsync(string key, Vector3 position, Quaternion rotation, Transform parent = null, CancellationToken ct = default)
        {
            var go = await _provider.InstantiateAsync(key, position, rotation, parent, ct);
            return TrackInstanceOrRelease(go);
        }

        public async UniTask<TComponent> InstantiateAsync<TComponent>(string key, Transform parent = null, CancellationToken ct = default)
            where TComponent : Component
        {
            var comp = await _provider.InstantiateAsync<TComponent>(key, parent, ct);
            if (comp == null) return null;
            return TrackInstanceOrRelease(comp.gameObject) != null ? comp : null;
        }

        public async UniTask<TComponent> InstantiateAsync<TComponent>(string key, Vector3 position, Quaternion rotation, Transform parent = null, CancellationToken ct = default)
            where TComponent : Component
        {
            var comp = await _provider.InstantiateAsync<TComponent>(key, position, rotation, parent, ct);
            if (comp == null) return null;
            return TrackInstanceOrRelease(comp.gameObject) != null ? comp : null;
        }

        public void Track(IDisposable handle)
        {
            if (handle == null) return;
            if (_disposed) { handle.Dispose(); return; }
            _handles.Add(handle);
        }

        public void ReleaseAll()
        {
            for (int i = _instances.Count - 1; i >= 0; i--)
            {
                if (_instances[i] != null)
                    _provider.ReleaseInstance(_instances[i]);
            }
            _instances.Clear();

            for (int i = _handles.Count - 1; i >= 0; i--)
                _handles[i].Dispose();
            _handles.Clear();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseAll();
        }

        private GameObject TrackInstanceOrRelease(GameObject go)
        {
            if (go == null) return null;
            if (_disposed)
            {
                _provider.ReleaseInstance(go);
                return null;
            }
            _instances.Add(go);
            return go;
        }
    }

    public sealed class AssetsModuleInstaller : IModuleInstaller
    {
        private readonly bool _useAddressables;

        public AssetsModuleInstaller(bool useAddressables = true)
        {
            _useAddressables = useAddressables;
        }

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<IAssetProvider>(scope =>
            {
                scope.TryResolve<ILogService>(out var log);
                return _useAddressables
                    ? new AddressablesAssetProvider(log)
                    : new ResourcesAssetProvider();
            });

            // Transient IAssetScope so every SceneScope / View gets its own auto-releasing scope
            container.RegisterTransient<IAssetScope>(scope =>
                scope.Resolve<IAssetProvider>().CreateScope());
        }
    }
}
