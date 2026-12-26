using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Pooling
{
    /// <summary>
    /// High-performance Unity Prefab Pool featuring:
    /// - Sync Prefab & registered Key spawns (0 async overhead) + Async Addressables spawns
    /// - Per-instance cached IPoolable[] (re-entrant safe, zero GetComponentsInChildren on Spawn/Despawn)
    /// - Automatic TrailRenderer & ParticleSystem cleanup on Despawn/Recycle
    /// - Per-group Hierarchy organization under [GameCore.PoolRoot]
    /// - Component caching, RecycleOldest, Spread Prewarm, DespawnAfter, DespawnAll, Stats, and SceneBound auto-cleanup
    /// </summary>
    public sealed partial class PrefabPoolService : IPrefabPoolService, IAsyncInitializable
    {
        private sealed class InstanceMeta
        {
            public IPoolable[] Poolables;
            public TrailRenderer[] Trails;
            public ParticleSystem[] Particles;
        }

        private sealed class PoolBucket : IDisposable
        {
            public string Name;
            public GameObject Prefab;
            public string Group;
            public int PeakActiveCount;
            public AssetHandle<GameObject> AssetHandle;
            public ObjectPool<GameObject> Pool;
            public readonly Dictionary<Type, Dictionary<GameObject, Component>> ComponentCache = new(2);
            public readonly Dictionary<GameObject, InstanceMeta> InstanceMetas = new(32);
            private bool _disposed;

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                ComponentCache.Clear();
                InstanceMetas.Clear();
                Pool?.Dispose();
                AssetHandle.Dispose();
            }
        }

        private readonly IAssetProvider _assets;
        private readonly ITimeService _time;
        private readonly IEventBus _eventBus;
        private readonly ILogService _log;
        private readonly PoolCatalogSO _catalog;

        private readonly Dictionary<string, PoolBucket> _bucketsByKey = new(32);
        private readonly Dictionary<GameObject, PoolBucket> _bucketsByPrefab = new(32);
        private readonly Dictionary<GameObject, PoolBucket> _instanceToBucket = new(256);
        private readonly Dictionary<GameObject, IDisposable> _pendingDespawns = new(32);
        private readonly Dictionary<string, Transform> _groupRoots = new(8);
        private readonly HashSet<string> _sceneBoundGroups = new();

        private static bool s_isQuitting;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticQuittingFlag()
        {
            s_isQuitting = false;
            Application.quitting -= HandleApplicationQuitting;
            Application.quitting += HandleApplicationQuitting;
        }

        private static void HandleApplicationQuitting() => s_isQuitting = true;

        private Transform _poolRoot;
        private bool _rootWasCreated;
        private bool _isDisposed;
        private IDisposable _sceneUnloadSub;

        private bool IsTearingDown => _isDisposed || s_isQuitting || (_rootWasCreated && _poolRoot == null);

        public int ActiveInstanceCount
        {
            get
            {
                RemoveDestroyedInstances();
                return _instanceToBucket.Count;
            }
        }

        public PrefabPoolService(
            IAssetProvider assets,
            ITimeService time = null,
            IEventBus eventBus = null,
            PoolCatalogSO catalog = null,
            ILogService log = null)
        {
            _assets = assets ?? throw new ArgumentNullException(nameof(assets));
            _time = time;
            _eventBus = eventBus;
            _catalog = catalog;
            _log = log;
        }

        public async UniTask InitializeAsync(CancellationToken ct)
        {
            if (_eventBus != null)
            {
                _sceneUnloadSub = _eventBus.Subscribe<SceneUnloadingEvent>(_ =>
                {
                    foreach (var group in _sceneBoundGroups)
                        ClearGroup(group);
                });
            }

            if (_catalog != null && _catalog.Entries != null)
            {
                for (int i = 0; i < _catalog.Entries.Count; i++)
                {
                    var e = _catalog.Entries[i];
                    if (e == null) continue;
                    if (e.SceneBound) RegisterSceneBoundGroup(e.Group);

                    if (e.Prefab != null)
                    {
                        string key = !string.IsNullOrEmpty(e.AssetKey) ? e.AssetKey : e.Prefab.name;
                        Prewarm(key, e.Prefab, e.PrewarmCount, e.Group, e.MaxSize, e.LimitMode);
                    }
                    else if (!string.IsNullOrEmpty(e.AssetKey))
                    {
                        await PrewarmAsync(e.AssetKey, e.PrewarmCount, e.Group, e.MaxSize, e.LimitMode, e.SpreadItemsPerFrame, ct);
                    }
                }
            }
        }

        public void RegisterSceneBoundGroup(string group)
        {
            if (!string.IsNullOrEmpty(group))
                _sceneBoundGroups.Add(group);
        }

        // ===========================
        // SYNC PREFAB & KEY REGISTRATION / PREWARM
        // ===========================
        public void Prewarm(GameObject prefab, int count, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand)
        {
            if (prefab == null || count <= 0 || IsTearingDown) return;
            var bucket = GetOrCreatePrefabBucket(prefab, group, maxSize, limitMode);
            bucket.Pool.Prewarm(count);
        }

        public void Prewarm(string poolKey, GameObject prefab, int count, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand)
        {
            if (prefab == null || IsTearingDown) return;
            var bucket = GetOrCreatePrefabBucket(prefab, group, maxSize, limitMode);
            if (!string.IsNullOrEmpty(poolKey))
                _bucketsByKey[poolKey] = bucket;

            if (count > 0)
                bucket.Pool.Prewarm(count);
        }

        public void RegisterKey(string poolKey, GameObject prefab, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand)
        {
            if (string.IsNullOrEmpty(poolKey) || prefab == null || IsTearingDown) return;
            var bucket = GetOrCreatePrefabBucket(prefab, group, maxSize, limitMode);
            _bucketsByKey[poolKey] = bucket;
        }

        // ===========================
        // DESPAWN, QUERY & GROUP CLEANUP
        // ===========================
        public bool IsSpawned(GameObject instance) => instance != null && _instanceToBucket.ContainsKey(instance);
        public bool IsSpawned(Component component) => component != null && _instanceToBucket.ContainsKey(component.gameObject);

        public bool TryGetStats(GameObject prefab, out PoolStats stats)
        {
            if (prefab != null && _bucketsByPrefab.TryGetValue(prefab, out var bucket))
            {
                bucket.Pool.RemoveDestroyedActive();
                stats = new PoolStats(bucket.Group, bucket.Pool.ActiveCount, bucket.Pool.InactiveCount);
                return true;
            }
            stats = default;
            return false;
        }

        public bool TryGetStats(string poolKey, out PoolStats stats)
        {
            if (!string.IsNullOrEmpty(poolKey) && _bucketsByKey.TryGetValue(poolKey, out var bucket))
            {
                bucket.Pool.RemoveDestroyedActive();
                stats = new PoolStats(bucket.Group, bucket.Pool.ActiveCount, bucket.Pool.InactiveCount);
                return true;
            }
            stats = default;
            return false;
        }

        /// <summary>
        /// Debug view of every pool with its prefab, for editor tooling (pool monitor). Allocates.
        /// </summary>
        public void GetDebugEntries(List<PoolDebugEntry> results)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            results.Clear();
            RemoveDestroyedInstances();
            var unique = new HashSet<PoolBucket>();

            foreach (var kv in _bucketsByKey)
            {
                if (kv.Value != null && unique.Add(kv.Value))
                    results.Add(ToDebugEntry(!string.IsNullOrEmpty(kv.Key) ? kv.Key : kv.Value.Name, kv.Value.Prefab, kv.Value));
            }

            foreach (var kv in _bucketsByPrefab)
            {
                if (kv.Value != null && unique.Add(kv.Value))
                    results.Add(ToDebugEntry(!string.IsNullOrEmpty(kv.Value.Name) ? kv.Value.Name : "<Prefab>", kv.Key, kv.Value));
            }
        }

        private static PoolDebugEntry ToDebugEntry(string name, GameObject prefab, PoolBucket bucket)
        {
            return new PoolDebugEntry(name, bucket.Group, prefab, bucket.Pool.ActiveCount, bucket.Pool.InactiveCount,
                bucket.PeakActiveCount, bucket.Pool.MaxCapacity);
        }

        public IReadOnlyList<PoolEntryStats> GetAllStats()
        {
            RemoveDestroyedInstances();
            var unique = new HashSet<PoolBucket>();
            var list = new List<PoolEntryStats>(_bucketsByKey.Count + _bucketsByPrefab.Count);

            foreach (var kv in _bucketsByKey)
            {
                if (kv.Value != null && unique.Add(kv.Value))
                {
                    string name = !string.IsNullOrEmpty(kv.Key) ? kv.Key : kv.Value.Name;
                    list.Add(new PoolEntryStats(name, kv.Value.Group, kv.Value.Pool.ActiveCount, kv.Value.Pool.InactiveCount, kv.Value.PeakActiveCount));
                }
            }

            foreach (var kv in _bucketsByPrefab)
            {
                if (kv.Value != null && unique.Add(kv.Value))
                {
                    string name = !string.IsNullOrEmpty(kv.Value.Name) ? kv.Value.Name : (kv.Key != null ? kv.Key.name : "<Prefab>");
                    list.Add(new PoolEntryStats(name, kv.Value.Group, kv.Value.Pool.ActiveCount, kv.Value.Pool.InactiveCount, kv.Value.PeakActiveCount));
                }
            }

            return list;
        }

        public void Despawn(Component component)
        {
            if (component != null) Despawn(component.gameObject);
        }

        public void Despawn(GameObject instance)
        {
            if (instance == null) return;

            CancelPendingDespawn(instance);

            if (IsTearingDown)
            {
                // During PlayMode exit / OnDestroy teardown, [GameCore.PoolRoot] may already be destroyed by Unity.
                // Never respawn [GameCore.PoolRoot] or reparent into a closing scene!
                _instanceToBucket.Remove(instance);
                return;
            }

            if (!_instanceToBucket.TryGetValue(instance, out var bucket))
            {
                DestroySafe(instance);
                return;
            }

            _instanceToBucket.Remove(instance);
            NotifyPoolables(bucket, instance, spawned: false);
            ResetTransientRenderers(bucket, instance);
            instance.SetActive(false);

            var groupRoot = EnsureGroupRoot(bucket.Group);
            if (groupRoot != null)
                instance.transform.SetParent(groupRoot, false);
            bucket.Pool.Return(instance);
        }

        public void DespawnAfter(Component component, float delaySeconds)
        {
            if (component != null) DespawnAfter(component.gameObject, delaySeconds);
        }

        public void DespawnAfter(GameObject instance, float delaySeconds)
        {
            if (instance == null) return;
            CancelPendingDespawn(instance);

            if (delaySeconds <= 0f)
            {
                Despawn(instance);
                return;
            }

            if (_time != null)
            {
                var timer = _time.ScheduleAfter(delaySeconds, () => Despawn(instance), useUnscaledTime: false);
                _pendingDespawns[instance] = timer;
            }
            else
            {
                var cts = new CancellationTokenSource();
                _pendingDespawns[instance] = cts;
                DespawnDelayFallbackAsync(instance, delaySeconds, cts.Token).Forget();
            }
        }

        public void DespawnGroup(string group)
        {
            var visited = new HashSet<PoolBucket>();
            var activeCopy = new List<GameObject>(32);
            CollectMatchingBuckets(group, _bucketsByKey.Values, visited);
            CollectMatchingBuckets(group, _bucketsByPrefab.Values, visited);

            foreach (var bucket in visited)
            {
                bucket.Pool.CopyActiveTo(activeCopy);
                for (int i = 0; i < activeCopy.Count; i++)
                    Despawn(activeCopy[i]);
            }
        }

        public void DespawnAll()
        {
            if (_instanceToBucket.Count == 0) return;
            var allActive = new List<GameObject>(_instanceToBucket.Keys);
            for (int i = 0; i < allActive.Count; i++)
                Despawn(allActive[i]);
        }

        public void ClearGroup(string group)
        {
            var toDispose = new HashSet<PoolBucket>();
            RemoveGroupKeys(group, _bucketsByKey, toDispose);
            RemoveGroupKeys(group, _bucketsByPrefab, toDispose);

            var activeCopy = new List<GameObject>(32);
            foreach (var bucket in toDispose)
            {
                bucket.Pool.CopyActiveTo(activeCopy);
                for (int i = 0; i < activeCopy.Count; i++)
                {
                    CancelPendingDespawn(activeCopy[i]);
                    _instanceToBucket.Remove(activeCopy[i]);
                }
                bucket.Dispose();
            }

            string normalized = NormalizeGroup(group);
            if (_groupRoots.TryGetValue(normalized, out var groupRoot))
            {
                _groupRoots.Remove(normalized);
                if (groupRoot != null)
                    DestroySafe(groupRoot.gameObject);
            }
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            _sceneUnloadSub?.Dispose();
            _sceneUnloadSub = null;

            foreach (var pending in _pendingDespawns.Values)
                pending.Dispose();
            _pendingDespawns.Clear();

            var uniqueBuckets = new HashSet<PoolBucket>(_bucketsByKey.Values);
            foreach (var b in _bucketsByPrefab.Values) uniqueBuckets.Add(b);
            foreach (var bucket in uniqueBuckets) bucket.Dispose();

            _bucketsByKey.Clear();
            _bucketsByPrefab.Clear();
            _instanceToBucket.Clear();
            _groupRoots.Clear();

            if (_poolRoot != null)
            {
                DestroySafe(_poolRoot.gameObject);
                _poolRoot = null;
            }
        }
    }
}
