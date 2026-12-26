using System.Collections;
using GameCore.Abstractions;
using GameCore.Assets;
using GameCore.Pooling;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace GameCore.Tests.PlayMode
{
    public sealed class PrefabPoolServicePlayModeTests
    {
        private PrefabPoolService _pool;
        private GameObject _prefab;

        [SetUp]
        public void SetUp()
        {
            _pool = new PrefabPoolService(new ResourcesAssetProvider());
            _prefab = new GameObject("PoolTestPrefab");
            _prefab.AddComponent<PoolProbe>();
        }

        [TearDown]
        public void TearDown()
        {
            _pool.Dispose();
            if (_prefab != null)
                Object.Destroy(_prefab);
        }

        [UnityTest]
        public IEnumerator SpawnDespawnSpawn_ReusesTheSameInstance_AndNotifiesIPoolable()
        {
            GameObject first = _pool.Spawn(_prefab);
            Assert.IsNotNull(first);
            Assert.IsTrue(first.activeSelf);
            Assert.IsTrue(_pool.IsSpawned(first));

            _pool.Despawn(first);
            Assert.IsFalse(first.activeSelf);
            Assert.IsFalse(_pool.IsSpawned(first));

            GameObject second = _pool.Spawn(_prefab);
            Assert.AreSame(first, second, "A despawned instance must be reused instead of instantiating a new one.");

            var probe = second.GetComponent<PoolProbe>();
            Assert.AreEqual(2, probe.SpawnedCount);
            Assert.AreEqual(1, probe.DespawnedCount);
            yield return null;
        }

        [UnityTest]
        public IEnumerator RecycleOldest_NeverExceedsMaxSize_AndHandsBackTheOldestInstance()
        {
            GameObject a = Spawn("Bullets", maxSize: 2, PoolLimitMode.RecycleOldest);
            GameObject b = Spawn("Bullets", maxSize: 2, PoolLimitMode.RecycleOldest);
            GameObject c = Spawn("Bullets", maxSize: 2, PoolLimitMode.RecycleOldest);

            Assert.AreNotSame(a, b);
            Assert.AreSame(a, c, "With the pool full, the oldest active instance must be recycled.");
            Assert.IsTrue(c.activeSelf);

            Assert.IsTrue(_pool.TryGetStats(_prefab, out PoolStats stats));
            Assert.AreEqual(2, stats.TotalCount);
            Assert.AreEqual(2, stats.ActiveCount);
            yield return null;
        }

        [UnityTest]
        public IEnumerator ReturnNull_RefusesToSpawnBeyondMaxSize()
        {
            Assert.IsNotNull(Spawn("Limited", maxSize: 1, PoolLimitMode.ReturnNull));
            Assert.IsNull(Spawn("Limited", maxSize: 1, PoolLimitMode.ReturnNull));
            yield return null;
        }

        [UnityTest]
        public IEnumerator DespawnGroup_ReturnsEveryActiveInstanceOfThatGroupOnly()
        {
            GameObject vfx1 = Spawn("Vfx");
            GameObject vfx2 = Spawn("Vfx");

            var otherPrefab = new GameObject("OtherPoolTestPrefab");
            try
            {
                GameObject enemy = _pool.Spawn(otherPrefab, Vector3.zero, Quaternion.identity, null, "Enemies");

                _pool.DespawnGroup("Vfx");

                Assert.IsFalse(_pool.IsSpawned(vfx1));
                Assert.IsFalse(_pool.IsSpawned(vfx2));
                Assert.IsTrue(_pool.IsSpawned(enemy), "Other groups must be left untouched.");

                Assert.IsTrue(_pool.TryGetStats(_prefab, out PoolStats stats));
                Assert.AreEqual(0, stats.ActiveCount);
                Assert.AreEqual(2, stats.InactiveCount);
            }
            finally
            {
                Object.Destroy(otherPrefab);
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator DespawnAfter_ReturnsTheInstanceOnceTheDelayElapses()
        {
            GameObject instance = _pool.Spawn(_prefab);

            _pool.DespawnAfter(instance, 0.05f);
            Assert.IsTrue(_pool.IsSpawned(instance), "Must still be active before the delay elapses.");

            yield return new WaitForSeconds(0.5f);

            Assert.IsFalse(_pool.IsSpawned(instance));
            Assert.IsFalse(instance.activeSelf);
        }

        [UnityTest]
        public IEnumerator Despawn_CancelsAPendingDespawnAfter_SoAReusedInstanceIsNotKilledEarly()
        {
            GameObject instance = _pool.Spawn(_prefab);
            _pool.DespawnAfter(instance, 0.2f);

            _pool.Despawn(instance);
            GameObject reused = _pool.Spawn(_prefab);
            Assert.AreSame(instance, reused);

            yield return new WaitForSeconds(0.5f);

            Assert.IsTrue(_pool.IsSpawned(reused), "The stale timer from the previous life must not despawn the reused instance.");
        }

        [UnityTest]
        public IEnumerator DestroyedInstance_IsNoLongerCountedAsActive()
        {
            GameObject destroyed = _pool.Spawn(_prefab);
            GameObject alive = _pool.Spawn(_prefab);
            _pool.DespawnAfter(destroyed, 100f);
            Object.Destroy(destroyed);
            yield return null;

            Assert.AreEqual(1, _pool.ActiveInstanceCount);
            Assert.IsTrue(_pool.TryGetStats(_prefab, out PoolStats stats));
            Assert.AreEqual(1, stats.ActiveCount);
            Assert.IsTrue(_pool.IsSpawned(alive));
        }

        private GameObject Spawn(string group, int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand)
        {
            return _pool.Spawn(_prefab, Vector3.zero, Quaternion.identity, null, group, maxSize, limitMode);
        }
    }
}
