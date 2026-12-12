using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Pooling
{
    public sealed partial class PrefabPoolService
    {
        // ===========================
        // SYNC PREFAB SPAWN SHORTHANDS
        // ===========================
        public GameObject Spawn(GameObject prefab)
            => Spawn(prefab, Vector3.zero, Quaternion.identity);

        public GameObject Spawn(GameObject prefab, Vector3 position)
            => Spawn(prefab, position, Quaternion.identity);

        public GameObject Spawn(GameObject prefab, Transform parent)
            => Spawn(prefab, parent != null ? parent.position : Vector3.zero, Quaternion.identity, parent);

        public GameObject Spawn(
            GameObject prefab,
            Vector3 position,
            Quaternion rotation,
            Transform parent = null,
            string group = "Default",
            int maxSize = 0,
            PoolLimitMode limitMode = PoolLimitMode.Expand)
        {
            if (prefab == null || IsTearingDown) return null;
            var bucket = GetOrCreatePrefabBucket(prefab, group, maxSize, limitMode);
            return SpawnFromBucket(bucket, position, rotation, parent);
        }

        public TComponent Spawn<TComponent>(TComponent prefab) where TComponent : Component
            => Spawn(prefab, Vector3.zero, Quaternion.identity);

        public TComponent Spawn<TComponent>(TComponent prefab, Vector3 position) where TComponent : Component
            => Spawn(prefab, position, Quaternion.identity);

        public TComponent Spawn<TComponent>(TComponent prefab, Transform parent) where TComponent : Component
            => Spawn(prefab, parent != null ? parent.position : Vector3.zero, Quaternion.identity, parent);

        public TComponent Spawn<TComponent>(
            TComponent prefab,
            Vector3 position,
            Quaternion rotation,
            Transform parent = null,
            string group = "Default",
            int maxSize = 0,
            PoolLimitMode limitMode = PoolLimitMode.Expand) where TComponent : Component
        {
            if (prefab == null || IsTearingDown) return null;
            var bucket = GetOrCreatePrefabBucket(prefab.gameObject, group, maxSize, limitMode);
            var go = SpawnFromBucket(bucket, position, rotation, parent);
            return go != null ? GetCachedComponent<TComponent>(bucket, go) : null;
        }

        // ===========================
        // SYNC KEY SPAWN (CATALOG / REGISTERED KEYS)
        // ===========================
        public GameObject Spawn(string poolKey)
            => Spawn(poolKey, Vector3.zero, Quaternion.identity, null);

        public GameObject Spawn(string poolKey, Vector3 position)
            => Spawn(poolKey, position, Quaternion.identity, null);

        public GameObject Spawn(string poolKey, Transform parent)
            => Spawn(poolKey, parent != null ? parent.position : Vector3.zero, Quaternion.identity, parent);

        public GameObject Spawn(string poolKey, Vector3 position, Quaternion rotation, Transform parent = null)
        {
            if (string.IsNullOrEmpty(poolKey)) return null;
            if (!_bucketsByKey.TryGetValue(poolKey, out var bucket))
            {
                _log?.Warn($"Pool key '{poolKey}' is not registered for sync Spawn. Add it to PoolCatalogSO, call RegisterKey/Prewarm, or use SpawnAsync.", "Pooling");
                return null;
            }
            return SpawnFromBucket(bucket, position, rotation, parent);
        }

        public TComponent Spawn<TComponent>(string poolKey) where TComponent : Component
            => Spawn<TComponent>(poolKey, Vector3.zero, Quaternion.identity, null);

        public TComponent Spawn<TComponent>(string poolKey, Vector3 position) where TComponent : Component
            => Spawn<TComponent>(poolKey, position, Quaternion.identity, null);

        public TComponent Spawn<TComponent>(string poolKey, Transform parent) where TComponent : Component
            => Spawn<TComponent>(poolKey, parent != null ? parent.position : Vector3.zero, Quaternion.identity, parent);

        public TComponent Spawn<TComponent>(string poolKey, Vector3 position, Quaternion rotation, Transform parent = null) where TComponent : Component
        {
            if (string.IsNullOrEmpty(poolKey)) return null;
            if (!_bucketsByKey.TryGetValue(poolKey, out var bucket))
            {
                _log?.Warn($"Pool key '{poolKey}' is not registered for sync Spawn<{typeof(TComponent).Name}>. Add it to PoolCatalogSO, call RegisterKey/Prewarm, or use SpawnAsync.", "Pooling");
                return null;
            }
            var go = SpawnFromBucket(bucket, position, rotation, parent);
            return go != null ? GetCachedComponent<TComponent>(bucket, go) : null;
        }

        // ===========================
        // ASYNC ADDRESSABLES APIs
        // ===========================
        public async UniTask PrewarmAsync(
            string assetKey,
            int count,
            string group = "Default",
            int maxSize = 0,
            PoolLimitMode limitMode = PoolLimitMode.Expand,
            int itemsPerFrame = 0,
            CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(assetKey) || count <= 0) return;
            var bucket = await GetOrCreateKeyBucketAsync(assetKey, group, maxSize, limitMode, ct);
            if (bucket == null) return;

            if (itemsPerFrame <= 0)
            {
                bucket.Pool.Prewarm(count);
                return;
            }

            int remaining = count;
            while (remaining > 0)
            {
                ct.ThrowIfCancellationRequested();
                int batch = Math.Min(itemsPerFrame, remaining);
                bucket.Pool.Prewarm(batch);
                remaining -= batch;
                if (remaining > 0)
                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }
        }

        public async UniTask<GameObject> SpawnAsync(
            string assetKey,
            Vector3 position,
            Quaternion rotation,
            Transform parent = null,
            string group = "Default",
            int maxSize = 0,
            PoolLimitMode limitMode = PoolLimitMode.Expand,
            CancellationToken ct = default)
        {
            var bucket = await GetOrCreateKeyBucketAsync(assetKey, group, maxSize, limitMode, ct);
            return bucket != null ? SpawnFromBucket(bucket, position, rotation, parent) : null;
        }

        public async UniTask<TComponent> SpawnAsync<TComponent>(
            string assetKey,
            Vector3 position,
            Quaternion rotation,
            Transform parent = null,
            string group = "Default",
            int maxSize = 0,
            PoolLimitMode limitMode = PoolLimitMode.Expand,
            CancellationToken ct = default) where TComponent : Component
        {
            var bucket = await GetOrCreateKeyBucketAsync(assetKey, group, maxSize, limitMode, ct);
            if (bucket == null) return null;
            var go = SpawnFromBucket(bucket, position, rotation, parent);
            return go != null ? GetCachedComponent<TComponent>(bucket, go) : null;
        }
    }
}
