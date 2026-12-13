using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Abstractions
{
    // ===========================
    // 3. POOLING
    // ===========================
    public interface IPoolable
    {
        void OnSpawned();
        void OnDespawned();
    }

    public enum PoolLimitMode : byte
    {
        Expand = 0,
        RecycleOldest = 1,
        ReturnNull = 2
    }

    public readonly struct PoolStats
    {
        public readonly string Group;
        public readonly int ActiveCount;
        public readonly int InactiveCount;
        public readonly int TotalCount;

        public PoolStats(string group, int activeCount, int inactiveCount)
        {
            Group = group;
            ActiveCount = activeCount;
            InactiveCount = inactiveCount;
            TotalCount = activeCount + inactiveCount;
        }
    }

    /// <summary>One pool as reported by PrefabPoolService.GetDebugEntries (editor tooling).</summary>
    public readonly struct PoolDebugEntry
    {
        public readonly string Name;
        public readonly string Group;
        /// <summary>Source prefab; null when the pool was created from an asset key that has not resolved to a prefab.</summary>
        public readonly GameObject Prefab;
        public readonly int ActiveCount;
        public readonly int InactiveCount;
        public readonly int PeakActiveCount;
        /// <summary>0 = unlimited.</summary>
        public readonly int MaxCapacity;

        public int TotalCount => ActiveCount + InactiveCount;

        public PoolDebugEntry(string name, string group, GameObject prefab, int activeCount, int inactiveCount, int peakActiveCount, int maxCapacity)
        {
            Name = name;
            Group = group;
            Prefab = prefab;
            ActiveCount = activeCount;
            InactiveCount = inactiveCount;
            PeakActiveCount = peakActiveCount;
            MaxCapacity = maxCapacity;
        }
    }

    public readonly struct PoolEntryStats
    {
        public readonly string Name;
        public readonly string Group;
        public readonly int ActiveCount;
        public readonly int InactiveCount;
        public readonly int TotalCount;
        public readonly int PeakActiveCount;

        public PoolEntryStats(string name, string group, int activeCount, int inactiveCount, int peakActiveCount)
        {
            Name = name;
            Group = group;
            ActiveCount = activeCount;
            InactiveCount = inactiveCount;
            TotalCount = activeCount + inactiveCount;
            PeakActiveCount = peakActiveCount;
        }
    }

    public interface IPrefabPoolService : IDisposable
    {
        // Sync prefab-direct APIs (0 async overhead)
        void Prewarm(GameObject prefab, int count, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand);
        void Prewarm(string poolKey, GameObject prefab, int count, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand);
        void RegisterKey(string poolKey, GameObject prefab, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand);

        GameObject Spawn(GameObject prefab);
        GameObject Spawn(GameObject prefab, Vector3 position);
        GameObject Spawn(GameObject prefab, Transform parent);
        GameObject Spawn(GameObject prefab, Vector3 position, Quaternion rotation, Transform parent = null, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand);

        TComponent Spawn<TComponent>(TComponent prefab) where TComponent : Component;
        TComponent Spawn<TComponent>(TComponent prefab, Vector3 position) where TComponent : Component;
        TComponent Spawn<TComponent>(TComponent prefab, Transform parent) where TComponent : Component;
        TComponent Spawn<TComponent>(TComponent prefab, Vector3 position, Quaternion rotation, Transform parent = null, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand) where TComponent : Component;

        // Sync key-based APIs (for prefabs registered via PoolCatalogSO or RegisterKey / Prewarm)
        GameObject Spawn(string poolKey);
        GameObject Spawn(string poolKey, Vector3 position);
        GameObject Spawn(string poolKey, Transform parent);
        GameObject Spawn(string poolKey, Vector3 position, Quaternion rotation, Transform parent = null);

        TComponent Spawn<TComponent>(string poolKey) where TComponent : Component;
        TComponent Spawn<TComponent>(string poolKey, Vector3 position) where TComponent : Component;
        TComponent Spawn<TComponent>(string poolKey, Transform parent) where TComponent : Component;
        TComponent Spawn<TComponent>(string poolKey, Vector3 position, Quaternion rotation, Transform parent = null) where TComponent : Component;

        // Async Addressables/IAssetProvider APIs
        UniTask PrewarmAsync(string assetKey, int count, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand, int itemsPerFrame = 0, CancellationToken ct = default);
        UniTask<GameObject> SpawnAsync(string assetKey, Vector3 position, Quaternion rotation, Transform parent = null, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand, CancellationToken ct = default);
        UniTask<TComponent> SpawnAsync<TComponent>(string assetKey, Vector3 position, Quaternion rotation, Transform parent = null, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand, CancellationToken ct = default) where TComponent : Component;

        // Despawn, Query & Group Cleanup
        void Despawn(GameObject instance);
        void Despawn(Component component);
        void DespawnAfter(GameObject instance, float delaySeconds);
        void DespawnAfter(Component component, float delaySeconds);
        void DespawnGroup(string group);
        void DespawnAll();
        void ClearGroup(string group);
        void RegisterSceneBoundGroup(string group);

        bool IsSpawned(GameObject instance);
        bool IsSpawned(Component component);
        bool TryGetStats(GameObject prefab, out PoolStats stats);
        bool TryGetStats(string poolKey, out PoolStats stats);
        IReadOnlyList<PoolEntryStats> GetAllStats();
    }
}
