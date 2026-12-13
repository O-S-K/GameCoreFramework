using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Assets
{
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
}
