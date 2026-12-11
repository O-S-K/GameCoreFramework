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
    /// Pure C# generic object pool supporting Expand, RecycleOldest (ring-style), and ReturnNull limit policies.
    /// </summary>
    public sealed class ObjectPool<T> : IDisposable where T : class
    {
        private readonly Stack<T> _inactive;
        private readonly LinkedList<T> _activeOrder = new();
        private readonly Dictionary<T, LinkedListNode<T>> _activeNodes;
        private readonly Func<T> _factory;
        private readonly Action<T> _onDestroy;
        private readonly Action<T> _onForceRecycle;
        private int _maxCapacity;
        private readonly PoolLimitMode _limitMode;

        public int ActiveCount => _activeNodes.Count;
        public int InactiveCount => _inactive.Count;
        public int TotalCount => _activeNodes.Count + _inactive.Count;
        public int MaxCapacity => _maxCapacity;

        /// <summary>
        /// Raises the pool's max capacity ceiling if a runtime caller requests a larger cap than PoolCatalogSO configured.
        /// Never shrinks an existing ceiling and leaves unlimited (0) pools untouched.
        /// </summary>
        public void EnsureMinMaxCapacity(int minCapacity)
        {
            if (_maxCapacity > 0 && minCapacity > _maxCapacity)
                _maxCapacity = minCapacity;
        }

        public ObjectPool(
            Func<T> factory,
            Action<T> onDestroy = null,
            int initialCapacity = 16,
            int maxCapacity = 0,
            PoolLimitMode limitMode = PoolLimitMode.Expand,
            Action<T> onForceRecycle = null)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _onDestroy = onDestroy;
            _onForceRecycle = onForceRecycle;
            _maxCapacity = Math.Max(0, maxCapacity);
            _limitMode = limitMode;
            _inactive = new Stack<T>(initialCapacity);
            _activeNodes = new Dictionary<T, LinkedListNode<T>>(initialCapacity);
        }

        public void Prewarm(int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (_maxCapacity > 0 && TotalCount >= _maxCapacity) break;
                var item = _factory();
                if (item != null) _inactive.Push(item);
            }
        }

        public T Rent()
        {
            T item = null;
            while (_inactive.Count > 0)
            {
                var candidate = _inactive.Pop();
                if (candidate != null && !candidate.Equals(null))
                {
                    item = candidate;
                    break;
                }
            }

            if (item == null)
            {
                if (_maxCapacity > 0 && TotalCount >= _maxCapacity)
                {
                    if (_limitMode == PoolLimitMode.ReturnNull)
                        return null;

                    if (_limitMode == PoolLimitMode.RecycleOldest && _activeOrder.First != null)
                    {
                        var oldest = _activeOrder.First.Value;
                        _activeOrder.RemoveFirst();
                        _activeNodes.Remove(oldest);
                        if (oldest is IPoolable oldPoolable) oldPoolable.OnDespawned();
                        _onForceRecycle?.Invoke(oldest);
                        item = oldest;
                    }
                }

                item ??= _factory();
            }

            if (item == null) return null;

            var node = _activeOrder.AddLast(item);
            _activeNodes[item] = node;

            if (item is IPoolable poolable)
                poolable.OnSpawned();

            return item;
        }

        public void Return(T item)
        {
            if (item == null || item.Equals(null)) return;
            if (!_activeNodes.TryGetValue(item, out var node)) return;

            _activeNodes.Remove(item);
            _activeOrder.Remove(node);

            if (item is IPoolable poolable)
                poolable.OnDespawned();

            if (_maxCapacity > 0 && _inactive.Count >= _maxCapacity)
            {
                _onDestroy?.Invoke(item);
                return;
            }

            _inactive.Push(item);
        }

        public void CopyActiveTo(List<T> target)
        {
            target.Clear();
            var node = _activeOrder.First;
            while (node != null)
            {
                target.Add(node.Value);
                node = node.Next;
            }
        }

        public void Dispose()
        {
            while (_inactive.Count > 0)
            {
                var item = _inactive.Pop();
                if (item != null && !item.Equals(null))
                    _onDestroy?.Invoke(item);
            }

            var node = _activeOrder.First;
            while (node != null)
            {
                var item = node.Value;
                if (item != null && !item.Equals(null))
                    _onDestroy?.Invoke(item);
                node = node.Next;
            }

            _activeOrder.Clear();
            _activeNodes.Clear();
        }
    }

    /// <summary>
    /// High-performance Unity Prefab Pool featuring:
    /// - Sync Prefab & registered Key spawns (0 async overhead) + Async Addressables spawns
    /// - Per-instance cached IPoolable[] (re-entrant safe, zero GetComponentsInChildren on Spawn/Despawn)
    /// - Automatic TrailRenderer & ParticleSystem cleanup on Despawn/Recycle
    /// - Per-group Hierarchy organization under [GameCore.PoolRoot]
    /// - Component caching, RecycleOldest, Spread Prewarm, DespawnAfter, DespawnAll, Stats, and SceneBound auto-cleanup
    /// </summary>
    public sealed class PrefabPoolService : IPrefabPoolService, IAsyncInitializable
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
            public string Group;
            public int PeakActiveCount;
            public AssetHandle<GameObject> AssetHandle;
            public ObjectPool<GameObject> Pool;
            public readonly Dictionary<(GameObject, Type), Component> ComponentCache = new(32);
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

        public int ActiveInstanceCount => _instanceToBucket.Count;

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

        // ===========================
        // DESPAWN, QUERY & GROUP CLEANUP
        // ===========================
        public bool IsSpawned(GameObject instance) => instance != null && _instanceToBucket.ContainsKey(instance);
        public bool IsSpawned(Component component) => component != null && _instanceToBucket.ContainsKey(component.gameObject);

        public bool TryGetStats(GameObject prefab, out PoolStats stats)
        {
            if (prefab != null && _bucketsByPrefab.TryGetValue(prefab, out var bucket))
            {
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
                stats = new PoolStats(bucket.Group, bucket.Pool.ActiveCount, bucket.Pool.InactiveCount);
                return true;
            }
            stats = default;
            return false;
        }

        public IReadOnlyList<PoolEntryStats> GetAllStats()
        {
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
                    if (bucket != null && obj != null)
                        bucket.InstanceMetas.Remove(obj);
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
                });

            bucket = new PoolBucket
            {
                Name = prefab != null ? prefab.name : "Unknown",
                Group = normalizedGroup,
                AssetHandle = handle,
                Pool = pool
            };

            return bucket;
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
            var key = (go, typeof(TComponent));
            if (bucket.ComponentCache.TryGetValue(key, out var cached) && cached != null)
                return (TComponent)cached;

            var comp = go.GetComponent<TComponent>();
            if (comp != null) bucket.ComponentCache[key] = comp;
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

    public sealed class PoolingModuleInstaller : IModuleInstaller
    {
        private readonly PoolCatalogSO _catalog;

        public PoolingModuleInstaller(PoolCatalogSO catalog = null) => _catalog = catalog;

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<IPrefabPoolService>(scope =>
            {
                scope.TryResolve<ITimeService>(out var time);
                scope.TryResolve<IEventBus>(out var bus);
                scope.TryResolve<ILogService>(out var log);
                return new PrefabPoolService(scope.Resolve<IAssetProvider>(), time, bus, _catalog, log);
            });
        }
    }
}
