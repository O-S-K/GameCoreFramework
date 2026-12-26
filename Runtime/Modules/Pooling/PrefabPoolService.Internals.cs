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
        // INTERNAL HELPERS
        // ===========================
        private GameObject SpawnFromBucket(PoolBucket bucket, Vector3 position, Quaternion rotation, Transform parent)
        {
            var go = bucket.Pool.Rent();
            if (go == null) return null;

            CancelPendingDespawn(go);

            var tr = go.transform;
            tr.SetParent(parent, false);
            tr.SetPositionAndRotation(position, rotation);
            go.SetActive(true);

            _instanceToBucket[go] = bucket;
            if (bucket.Pool.ActiveCount > bucket.PeakActiveCount)
                bucket.PeakActiveCount = bucket.Pool.ActiveCount;
            NotifyPoolables(bucket, go, spawned: true);
            return go;
        }

        private PoolBucket GetOrCreatePrefabBucket(GameObject prefab, string group, int maxSize, PoolLimitMode limitMode)
        {
            if (_bucketsByPrefab.TryGetValue(prefab, out var existing))
            {
                if (maxSize > 0) existing.Pool.EnsureMinMaxCapacity(maxSize);
                return existing;
            }

            var bucket = CreateBucket(prefab, default, group, maxSize, limitMode);
            _bucketsByPrefab[prefab] = bucket;
            return bucket;
        }

        private async UniTask<PoolBucket> GetOrCreateKeyBucketAsync(
            string assetKey, string group, int maxSize, PoolLimitMode limitMode, CancellationToken ct)
        {
            if (_bucketsByKey.TryGetValue(assetKey, out var existing))
            {
                if (maxSize > 0) existing.Pool.EnsureMinMaxCapacity(maxSize);
                return existing;
            }

            var handle = await _assets.LoadAsync<GameObject>(assetKey, ct);
            if (!handle.IsValid) return null;

            if (_bucketsByKey.TryGetValue(assetKey, out existing))
            {
                handle.Dispose();
                return existing;
            }

            var bucket = CreateBucket(handle.Asset, handle, group, maxSize, limitMode);
            _bucketsByKey[assetKey] = bucket;
            return bucket;
        }

        private PoolBucket CreateBucket(GameObject prefab, AssetHandle<GameObject> handle, string group, int maxSize, PoolLimitMode limitMode)
        {
            string normalizedGroup = NormalizeGroup(group);
            var groupRoot = EnsureGroupRoot(normalizedGroup);

            PoolBucket bucket = null;
            var pool = new ObjectPool<GameObject>(
                factory: () =>
                {
                    var obj = UnityEngine.Object.Instantiate(prefab, groupRoot);
                    obj.SetActive(false);
                    if (bucket != null)
                        CacheInstanceMeta(bucket, obj);
                    return obj;
                },
                onDestroy: obj =>
                {
                    ForgetInstance(bucket, obj);
                    DestroySafe(obj);
                },
                maxCapacity: maxSize,
                limitMode: limitMode,
                onForceRecycle: recycled =>
                {
                    CancelPendingDespawn(recycled);
                    if (bucket != null)
                    {
                        NotifyPoolables(bucket, recycled, spawned: false);
                        ResetTransientRenderers(bucket, recycled);
                    }
                },
                onLost: lost => ForgetInstance(bucket, lost));

            bucket = new PoolBucket
            {
                Name = prefab != null ? prefab.name : "Unknown",
                Prefab = prefab,
                Group = normalizedGroup,
                AssetHandle = handle,
                Pool = pool
            };

            return bucket;
        }

        private void ForgetInstance(PoolBucket bucket, GameObject instance)
        {
            CancelPendingDespawn(instance);
            _instanceToBucket.Remove(instance);
            bucket.InstanceMetas.Remove(instance);
            foreach (var components in bucket.ComponentCache.Values)
                components.Remove(instance);
        }

        private void RemoveDestroyedInstances()
        {
            foreach (var bucket in _bucketsByKey.Values) bucket.Pool.RemoveDestroyedActive();
            foreach (var bucket in _bucketsByPrefab.Values) bucket.Pool.RemoveDestroyedActive();
        }

        private static void CacheInstanceMeta(PoolBucket bucket, GameObject go)
        {
            var poolables = go.GetComponentsInChildren<IPoolable>(includeInactive: true);
            var trails = go.GetComponentsInChildren<TrailRenderer>(includeInactive: true);
            var particles = go.GetComponentsInChildren<ParticleSystem>(includeInactive: true);

            if (poolables.Length > 0 || trails.Length > 0 || particles.Length > 0)
            {
                bucket.InstanceMetas[go] = new InstanceMeta
                {
                    Poolables = poolables.Length > 0 ? poolables : null,
                    Trails = trails.Length > 0 ? trails : null,
                    Particles = particles.Length > 0 ? particles : null
                };
            }
        }

        private static void NotifyPoolables(PoolBucket bucket, GameObject go, bool spawned)
        {
            if (!bucket.InstanceMetas.TryGetValue(go, out var meta) || meta.Poolables == null)
                return;

            var list = meta.Poolables;
            for (int i = 0; i < list.Length; i++)
            {
                if (spawned) list[i].OnSpawned();
                else list[i].OnDespawned();
            }
        }

        private static void ResetTransientRenderers(PoolBucket bucket, GameObject go)
        {
            if (!bucket.InstanceMetas.TryGetValue(go, out var meta))
                return;

            if (meta.Trails != null)
            {
                for (int i = 0; i < meta.Trails.Length; i++)
                {
                    if (meta.Trails[i] != null)
                        meta.Trails[i].Clear();
                }
            }

            if (meta.Particles != null)
            {
                for (int i = 0; i < meta.Particles.Length; i++)
                {
                    if (meta.Particles[i] != null)
                        meta.Particles[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                }
            }
        }

        private static TComponent GetCachedComponent<TComponent>(PoolBucket bucket, GameObject go) where TComponent : Component
        {
            if (!bucket.ComponentCache.TryGetValue(typeof(TComponent), out var components))
                bucket.ComponentCache[typeof(TComponent)] = components = new Dictionary<GameObject, Component>(32);
            if (components.TryGetValue(go, out var cached) && cached != null)
                return (TComponent)cached;

            var comp = go.GetComponent<TComponent>();
            if (comp != null) components[go] = comp;
            return comp;
        }

        private static void CollectMatchingBuckets(string group, IEnumerable<PoolBucket> source, HashSet<PoolBucket> results)
        {
            string normalized = NormalizeGroup(group);
            foreach (var bucket in source)
            {
                if (string.Equals(bucket.Group, normalized, StringComparison.Ordinal))
                    results.Add(bucket);
            }
        }

        private static void RemoveGroupKeys<TKey>(string group, Dictionary<TKey, PoolBucket> dict, HashSet<PoolBucket> removedBuckets)
        {
            string normalized = NormalizeGroup(group);
            var toRemove = new List<TKey>();
            foreach (var kv in dict)
            {
                if (string.Equals(kv.Value.Group, normalized, StringComparison.Ordinal))
                {
                    removedBuckets.Add(kv.Value);
                    toRemove.Add(kv.Key);
                }
            }

            for (int i = 0; i < toRemove.Count; i++)
                dict.Remove(toRemove[i]);
        }

        private static string NormalizeGroup(string group) => string.IsNullOrEmpty(group) ? "Default" : group;

        private void CancelPendingDespawn(GameObject instance)
        {
            if (_pendingDespawns.TryGetValue(instance, out var pending))
            {
                _pendingDespawns.Remove(instance);
                if (pending is CancellationTokenSource cts) cts.Cancel();
                pending.Dispose();
            }
        }

        private async UniTaskVoid DespawnDelayFallbackAsync(GameObject instance, float delaySeconds, CancellationToken ct)
        {
            try
            {
                await UniTask.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken: ct);
                Despawn(instance);
            }
            catch (OperationCanceledException) { }
        }

        private Transform EnsurePoolRoot()
        {
            if (IsTearingDown) return null;
            if (_poolRoot == null)
            {
                var go = new GameObject("[GameCore.PoolRoot]");
                if (Application.isPlaying)
                    UnityEngine.Object.DontDestroyOnLoad(go);
                _poolRoot = go.transform;
                _rootWasCreated = true;
            }
            return _poolRoot;
        }

        private static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        private Transform EnsureGroupRoot(string group)
        {
            if (IsTearingDown) return null;
            string normalized = NormalizeGroup(group);
            if (_groupRoots.TryGetValue(normalized, out var existing) && existing != null)
                return existing;

            var root = EnsurePoolRoot();
            if (root == null) return null;

            var groupGo = new GameObject($"[Group] {normalized}");
            groupGo.transform.SetParent(root, false);
            _groupRoots[normalized] = groupGo.transform;
            return groupGo.transform;
        }
    }
}
