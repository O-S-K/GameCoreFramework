using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Editor.Performance;
using GameCore.Kernel;
using GameCore.Pooling;
using GameCore.Storage;
using GameCore.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace GameCore.Tests
{
    public sealed class PerformanceFrameworkTests
    {
        private sealed class DummySwapItem : ISwapBackItem
        {
            public int Id;
            public int SwapIndex { get; set; } = -1;
            public DummySwapItem(int id) => Id = id;
        }

        private sealed class FakeStorageService : IStorageService
        {
            public StorageOptions DefaultOptions { get; set; } = StorageOptions.Default;
            public int SaveCount;
            public string LastKey;
            public object LastValue;
            public UniTask<bool>? AsyncResult;

            public void RegisterSerializer(ISerializer serializer) { }
            public void RegisterBackend(IStorageBackend backend) { }

            public bool Save<T>(string key, T data, StorageOptions? options = null)
            {
                SaveCount++;
                LastKey = key;
                LastValue = data;
                return true;
            }

            public UniTask<bool> SaveAsync<T>(string key, T data, StorageOptions? options = null, CancellationToken ct = default)
            {
                bool saved = Save(key, data, options);
                return AsyncResult ?? UniTask.FromResult(saved);
            }

            public bool TryLoad<T>(string key, out T data, StorageOptions? options = null) { data = default; return false; }
            public T Load<T>(string key, T defaultValue = default, StorageOptions? options = null) => defaultValue;
            public UniTask<(bool found, T data)> TryLoadAsync<T>(string key, StorageOptions? options = null, CancellationToken ct = default) => UniTask.FromResult((false, default(T)));
            public UniTask<T> LoadAsync<T>(string key, T defaultValue = default, StorageOptions? options = null, CancellationToken ct = default) => UniTask.FromResult(defaultValue);
            public bool Exists(string key, StorageOptions? options = null) => false;
            public void Delete(string key, StorageOptions? options = null) { }
            public void DeleteAll(StorageOptions? options = null) { }
            public string[] ListKeys(StorageOptions? options = null) => Array.Empty<string>();
            public byte[] ExportRawBytes(string key, StorageOptions? options = null) => Array.Empty<byte>();
            public bool ImportRawBytes(string key, byte[] rawBytes, StorageOptions? options = null) => false;
        }

        private sealed class TestHudView : UIViewBase
        {
            public Canvas ExposeIsolate(RectTransform rt) => IsolateDynamicContainer(rt);
        }

        private sealed class TestCoalescedPresenter : UIPresenterBase<TestHudView, object>
        {
            protected override UniTask OnOpenAsync(object model, CancellationToken ct) => UniTask.CompletedTask;
            public void TriggerDirty(bool immediate = false) => MarkDirty(immediate);
            public bool TryFlush(float dt, float interval = 0.08f) => ConsumeDirty(dt, interval);
        }

        [Test]
        public void SwapBackList_AddDedupAndSwapRemove_MaintainsDenseIndices()
        {
            var list = new SwapBackList<DummySwapItem>(4);
            var a = new DummySwapItem(1);
            var b = new DummySwapItem(2);
            var c = new DummySwapItem(3);

            Assert.IsTrue(list.Add(a));
            Assert.IsTrue(list.Add(b));
            Assert.IsTrue(list.Add(c));
            Assert.IsFalse(list.Add(b), "Duplicate Add must be ignored in O(1) (safe with RecycleOldest).");
            Assert.AreEqual(3, list.Count);
            Assert.AreEqual(0, a.SwapIndex);
            Assert.AreEqual(1, b.SwapIndex);
            Assert.AreEqual(2, c.SwapIndex);

            // Remove middle -> c swaps into slot 1
            Assert.IsTrue(list.Remove(b));
            Assert.AreEqual(2, list.Count);
            Assert.AreEqual(-1, b.SwapIndex);
            Assert.IsFalse(list.Contains(b));
            Assert.IsTrue(list.Contains(c));
            Assert.AreEqual(1, c.SwapIndex);
            Assert.AreSame(c, list[1]);

            list.Clear();
            Assert.AreEqual(0, list.Count);
            Assert.AreEqual(-1, a.SwapIndex);
            Assert.AreEqual(-1, c.SwapIndex);
        }

        [Test]
        public void SpatialHashGrid2D_InsertAndQueryCellCandidates_FindsNearbyEntries()
        {
            var grid = new SpatialHashGrid2D(halfWorld: 50f, cellSize: 2.5f, maxEntries: 64);
            grid.Clear();

            grid.Insert(0, new Vector3(1f, 0f, 1f));
            grid.Insert(1, new Vector3(2f, 0f, 1.5f));
            grid.Insert(2, new Vector3(40f, 0f, 40f));

            var found = new List<int>(8);
            int count = grid.QueryCellCandidates(new Vector3(1.5f, 0f, 1.2f), radius: 3f, found);

            Assert.AreEqual(2, count);
            Assert.IsTrue(found.Contains(0));
            Assert.IsTrue(found.Contains(1));
            Assert.IsFalse(found.Contains(2));
        }

        [Test]
        public void ObjectPool_EnsureMinMaxCapacity_LiftsCeilingWithoutShrinking()
        {
            int created = 0;
            using var pool = new ObjectPool<object>(() => ++created, maxCapacity: 2, limitMode: PoolLimitMode.ReturnNull);

            Assert.IsNotNull(pool.Rent());
            Assert.IsNotNull(pool.Rent());
            Assert.IsNull(pool.Rent(), "Should hit initial cap of 2.");

            pool.EnsureMinMaxCapacity(5);
            Assert.AreEqual(5, pool.MaxCapacity);
            Assert.IsNotNull(pool.Rent(), "Should allow renting after ceiling raised to 5.");

            pool.EnsureMinMaxCapacity(3);
            Assert.AreEqual(5, pool.MaxCapacity, "Must never shrink existing ceiling.");
        }

        [Test]
        public void AutoSaveService_RegisterSourceAndMarkDirty_CoalescesAndSaves()
        {
            var storage = new FakeStorageService();
            using var autoSave = new AutoSaveService(storage);
            int gold = 100;

            autoSave.RegisterSource("meta", () => gold, defaultDebounceSeconds: 0.5f);

            // Rapidly dirty 50 times -> should coalesce into 1 save
            for (int i = 0; i < 50; i++)
            {
                gold += 10;
                autoSave.MarkDirty("meta");
            }

            autoSave.UnscaledTick(0.25f);
            Assert.AreEqual(0, storage.SaveCount, "Should wait for debounce window.");

            autoSave.UnscaledTick(0.30f);
            Assert.AreEqual(1, storage.SaveCount, "Should flush exactly once after debounce.");
            Assert.AreEqual("meta", storage.LastKey);
            Assert.AreEqual(600, storage.LastValue);
        }

        [Test]
        public void AutoSaveService_RetriesASaveThatFailed()
        {
            var storage = new FakeStorageService { AsyncResult = UniTask.FromResult(false) };
            using var autoSave = new AutoSaveService(storage);
            autoSave.MarkDirty("meta", () => 1, debounceSeconds: 0.5f);

            autoSave.UnscaledTick(1f);
            Assert.AreEqual(1, storage.SaveCount);

            storage.AsyncResult = null;
            autoSave.UnscaledTick(60f);
            Assert.AreEqual(2, storage.SaveCount, "A failed save must be tried again.");

            autoSave.UnscaledTick(60f);
            Assert.AreEqual(2, storage.SaveCount);
        }

        [Test]
        public void AutoSaveService_FlushImmediate_SavesAgainWhatIsStillInFlight()
        {
            var pending = new UniTaskCompletionSource<bool>();
            var storage = new FakeStorageService { AsyncResult = pending.Task };
            using var autoSave = new AutoSaveService(storage);
            int gold = 1;
            autoSave.MarkDirty("meta", () => gold, debounceSeconds: 0.5f);
            autoSave.UnscaledTick(1f);

            gold = 2;
            autoSave.FlushAllImmediate();
            Assert.AreEqual(2, storage.SaveCount, "The app may be killed before the background save lands.");
            Assert.AreEqual(2, storage.LastValue);

            pending.TrySetResult(true);
            autoSave.FlushAllImmediate();
            Assert.AreEqual(2, storage.SaveCount);
        }

        [Test]
        public void AutoSaveService_FlushImmediate_OneBrokenProviderDoesNotStopTheOthers()
        {
            var storage = new FakeStorageService();
            var autoSave = new AutoSaveService(storage);
            autoSave.MarkDirty<int>("broken", () => throw new InvalidOperationException("broken provider"));
            autoSave.MarkDirty("meta", () => 5);

            UnityEngine.TestTools.LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("broken provider"));
            autoSave.FlushAllImmediate();

            Assert.AreEqual("meta", storage.LastKey);
            Assert.AreEqual(1, storage.SaveCount);
        }

        [Test]
        public void UIViewBase_IsolateDynamicContainer_AddsNestedCanvasWithoutRaycaster()
        {
            var rootGo = new GameObject("TestHudRoot");
            var childGo = new GameObject("DynamicContainer");
            childGo.transform.SetParent(rootGo.transform, false);

            try
            {
                var view = rootGo.AddComponent<TestHudView>();
                var childRt = childGo.AddComponent<RectTransform>();

                var c1 = view.ExposeIsolate(childRt);
                var c2 = view.ExposeIsolate(childRt);

                Assert.IsNotNull(c1);
                Assert.AreSame(c1, c2, "IsolateDynamicContainer should be idempotent.");
                Assert.IsFalse(c1.overrideSorting);
                Assert.IsNull(childGo.GetComponent<GraphicRaycaster>(), "Dynamic sub-canvas must not add GraphicRaycaster.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(rootGo);
            }
        }

        [Test]
        public void UIPresenterBase_MarkDirtyAndConsumeDirty_ThrottlesAndSupportsImmediate()
        {
            var presenter = new TestCoalescedPresenter();
            presenter.TriggerDirty(immediate: false);

            Assert.IsFalse(presenter.TryFlush(0.03f, 0.08f));
            Assert.IsFalse(presenter.TryFlush(0.03f, 0.08f));
            Assert.IsTrue(presenter.TryFlush(0.03f, 0.08f), "Should flush once accumulated dt >= 0.08s.");
            Assert.IsFalse(presenter.TryFlush(0.10f, 0.08f), "Dirty flag should clear after flush.");

            presenter.TriggerDirty(immediate: true);
            Assert.IsTrue(presenter.TryFlush(0.001f, 0.08f), "Immediate dirty must bypass throttle interval.");
        }

        [Test]
        public void ProjectPerformanceAuditor_RunsCleanlyOnProjectAssets()
        {
            var report = ProjectPerformanceAuditor.RunAudit("Assets");
            Assert.IsNotNull(report);
            Assert.GreaterOrEqual(report.MaterialsScanned, 0);
            Assert.GreaterOrEqual(report.PrefabsScanned, 0);
        }
    }
}
