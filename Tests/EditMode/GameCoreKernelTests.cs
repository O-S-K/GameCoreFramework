using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.Pooling;
using GameCore.Storage;
using NUnit.Framework;

namespace GameCore.Tests
{
    public sealed class GameCoreKernelTests
    {
        private interface IAlpha { }
        private interface IBeta { }

        private sealed class AlphaService : IAlpha, IDisposable
        {
            private readonly List<string> _log;
            public AlphaService(List<string> log) => _log = log;
            public void Dispose() => _log.Add("Alpha");
        }

        private sealed class BetaService : IBeta, IDisposable
        {
            private readonly List<string> _log;
            public BetaService(IAlpha _, List<string> log) => _log = log;
            public void Dispose() => _log.Add("Beta");
        }

        private readonly struct TestScoreEvent : IEvent
        {
            public readonly int Score;
            public TestScoreEvent(int score) => Score = score;
        }

        [Serializable]
        public sealed class SampleSave : IVersionedData
        {
            public int SchemaVersion { get; set; } = 1;
            public string PlayerName;
            public int Coins;
        }

        [Test]
        public void ServiceContainer_DisposesInLifoOrder_AndResolvesChildScopes()
        {
            var disposed = new List<string>();
            var root = new ServiceContainer();
            root.RegisterSingleton<IAlpha>(_ => new AlphaService(disposed));
            root.RegisterSingleton<IBeta>(s => new BetaService(s.Resolve<IAlpha>(), disposed));
            root.Validate();

            var child = root.CreateChildScope();
            Assert.IsNotNull(child.Resolve<IBeta>());

            root.Dispose();
            Assert.AreEqual(new[] { "Beta", "Alpha" }, disposed);
        }

        [Test]
        public void ServiceContainer_ResolveAll_CollectsMultiBindings()
        {
            using var root = new ServiceContainer();
            root.RegisterCollectionItem<string>(_ => "A");
            root.RegisterCollectionItem<string>(_ => "B");

            var all = root.ResolveAll<string>();
            Assert.AreEqual(2, all.Count);
        }

        [Test]
        public void EventBus_SupportsStickyReplayAndSubscriptionBag()
        {
            using var bus = new EventBus();
            bus.Publish(new TestScoreEvent(42), sticky: true);

            int received = 0;
            using (var bag = new SubscriptionBag())
            {
                bag.Add(bus.Subscribe<TestScoreEvent>(e => received = e.Score, replayLast: true));
                Assert.AreEqual(42, received);

                bus.Publish(new TestScoreEvent(99));
                Assert.AreEqual(99, received);
            }

            bus.Publish(new TestScoreEvent(123));
            Assert.AreEqual(99, received); // Unsubscribed via SubscriptionBag
        }

        [Test]
        public void ReactiveValue_And_ReactiveList_NotifyCleanly()
        {
            using var gold = new ReactiveValue<int>(10);
            int observed = 0;
            using var sub = gold.Subscribe(v => observed = v, invokeImmediately: true);
            Assert.AreEqual(10, observed);

            gold.Value = 25;
            Assert.AreEqual(25, observed);

            using var list = new ReactiveList<string>();
            int resetCount = 0;
            using var listSub = list.Subscribe(e =>
            {
                if (e.Operation == CollectionChangeOp.Reset) resetCount++;
            });

            list.AddRange(new[] { "Sword", "Shield", "Potion" });
            Assert.AreEqual(3, list.Count);
            Assert.AreEqual(1, resetCount);
        }

        [Test]
        public void ObjectPool_RecycleOldest_RespectsMaxCapacity()
        {
            int created = 0;
            using var pool = new ObjectPool<string>(
                factory: () => $"Item_{++created}",
                maxCapacity: 2,
                limitMode: PoolLimitMode.RecycleOldest);

            var a = pool.Rent();
            var b = pool.Rent();
            var c = pool.Rent(); // Should recycle 'a'

            Assert.AreEqual("Item_1", a);
            Assert.AreEqual("Item_2", b);
            Assert.AreEqual("Item_1", c);
            Assert.AreEqual(2, pool.TotalCount);
        }

        [TestCase(PoolLimitMode.ReturnNull)]
        [TestCase(PoolLimitMode.RecycleOldest)]
        public void ObjectPool_AtCapacity_FreesSlotsOfDestroyedObjects(PoolLimitMode mode)
        {
            using var pool = new ObjectPool<UnityEngine.GameObject>(
                () => new UnityEngine.GameObject("Pooled"), UnityEngine.Object.DestroyImmediate, maxCapacity: 1, limitMode: mode);

            UnityEngine.Object.DestroyImmediate(pool.Rent());

            Assert.IsTrue(pool.Rent() != null, "The destroyed object must not hold its slot.");
            Assert.AreEqual(1, pool.TotalCount);
        }

        [Test]
        public void ObjectPool_WithoutLimit_DoesNotKeepDestroyedObjectsForever()
        {
            int lost = 0;
            using var pool = new ObjectPool<UnityEngine.GameObject>(
                () => new UnityEngine.GameObject("Pooled"), UnityEngine.Object.DestroyImmediate, onLost: _ => lost++);

            for (int i = 0; i < 1000; i++)
                UnityEngine.Object.DestroyImmediate(pool.Rent());

            Assert.LessOrEqual(pool.ActiveCount, 64);
            Assert.AreEqual(1000, pool.ActiveCount + lost);
        }

        [Test]
        public void StorageService_EmptyPrimaryFile_RecoversFromBackup()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "GameCoreEmptySave_" + Guid.NewGuid().ToString("N"));
            try
            {
                var storage = new StorageService();
                var opt = StorageOptions.Custom(tempDir);
                opt.KeepBackup = true;
                opt.Compress = false;
                opt.Encrypt = false;
                storage.Save("list", new List<int> { 1 }, opt);
                storage.Save("list", new List<int> { 1, 2 }, opt);
                File.WriteAllBytes(Path.Combine(tempDir, "list.json"), Array.Empty<byte>());

                Assert.IsTrue(storage.TryLoad("list", out List<int> loaded, opt));
                CollectionAssert.AreEqual(new[] { 1 }, loaded);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void StorageService_ReadsPlaintextSave_OnlyWhenMigrationIsOn()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "GameCorePlainSave_" + Guid.NewGuid().ToString("N"));
            try
            {
                var opt = StorageOptions.Custom(tempDir);
                opt.Encrypt = true;
                new StorageService().Save("list", new List<int> { 7 }, opt); // no key yet, so written unencrypted

                var strict = new StorageService(encryptor: new AesEncryptor("secret", 1000));
                Assert.IsFalse(strict.TryLoad("list", out List<int> _, opt));

                var migrating = new StorageService(encryptor: new AesEncryptor("secret", 1000), migratePlaintextSaves: true);
                Assert.IsTrue(migrating.TryLoad("list", out List<int> loaded, opt));
                CollectionAssert.AreEqual(new[] { 7 }, loaded);

                migrating.Save("list", loaded, opt);
                Assert.IsTrue(strict.TryLoad("list", out loaded, opt), "The next save must be encrypted.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void StorageService_JsonCompressedEncrypted_RoundTrip_And_BackupRecovery()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "GameCoreStorageTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                var storage = new StorageService(
                    encryptor: new AesEncryptor("unit-test-secret"),
                    compressor: new GZipCompressor());

                var opt = new StorageOptions
                {
                    Format = StorageFormat.Json,
                    Location = StorageLocation.CustomPath,
                    CustomRootPath = tempDir,
                    Encrypt = true,
                    Compress = true,
                    KeepBackup = true
                };

                var v1 = new SampleSave { PlayerName = "Hero", Coins = 100 };
                Assert.IsTrue(storage.Save("profile", v1, opt));

                var v2 = new SampleSave { PlayerName = "Hero", Coins = 250 };
                Assert.IsTrue(storage.Save("profile", v2, opt)); // Creates .bak with v1

                var loaded = storage.Load<SampleSave>("profile", null, opt);
                Assert.IsNotNull(loaded);
                Assert.AreEqual(250, loaded.Coins);

                // Corrupt 1 single bit in authenticated AES-HMAC file and verify instant tamper rejection + .bak recovery
                string primaryPath = Path.Combine(tempDir, "profile.dat");
                byte[] rawFile = File.ReadAllBytes(primaryPath);
                rawFile[rawFile.Length / 2] ^= 0x01; // Flip 1 bit
                File.WriteAllBytes(primaryPath, rawFile);

                Assert.IsTrue(storage.TryLoad<SampleSave>("profile", out var recovered, opt));
                Assert.AreEqual(100, recovered.Coins);

                // Verify Binary serializer, Cloud Export/Import, and DeleteAll
                var binOpt = StorageOptions.Custom(tempDir, StorageFormat.Binary);
                byte[] sampleBin = { 1, 2, 3, 4, 5 };
                Assert.IsTrue(storage.Save("raw_bin", sampleBin, binOpt));
                Assert.IsTrue(storage.TryLoad<byte[]>("raw_bin", out var loadedBin, binOpt));
                Assert.AreEqual(sampleBin, loadedBin);

                byte[] exported = storage.ExportRawBytes("raw_bin", binOpt);
                Assert.IsTrue(storage.ImportRawBytes("raw_bin_copy", exported, binOpt));
                Assert.IsTrue(storage.Exists("raw_bin_copy", binOpt));

                // Verify AutoSave multi-slot composite key (same key in 2 subfolders don't overwrite each other)
                using var autoSave = new AutoSaveService(storage);
                var s1 = StorageOptions.Custom(Path.Combine(tempDir, "S1"));
                var s2 = StorageOptions.Custom(Path.Combine(tempDir, "S2"));
                autoSave.MarkDirty("profile", () => new SampleSave { PlayerName = "Slot1", Coins = 11 }, s1);
                autoSave.MarkDirty("profile", () => new SampleSave { PlayerName = "Slot2", Coins = 22 }, s2);
                autoSave.FlushAllImmediate();
                Assert.AreEqual(11, storage.Load<SampleSave>("profile", null, s1).Coins);
                Assert.AreEqual(22, storage.Load<SampleSave>("profile", null, s2).Coins);

                storage.DeleteAll(binOpt);
                Assert.IsFalse(storage.Exists("raw_bin", binOpt));
                Assert.IsFalse(storage.Exists("raw_bin_copy", binOpt));
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
        }

        private sealed class AutoWiredConsumer
        {
            public readonly IAlpha Alpha;
            public readonly IBeta Beta;
            public readonly string OptionalLabel;

            public AutoWiredConsumer(IAlpha alpha, IBeta beta, string optionalLabel = "default")
            {
                Alpha = alpha;
                Beta = beta;
                OptionalLabel = optionalLabel;
            }
        }

        [Test]
        public void ServiceContainer_AutoWire_ResolvesConstructorInOneLine_AndCoreFacadeWorks()
        {
            var disposed = new List<string>();
            using var root = new ServiceContainer();
            root.RegisterInstance(disposed);
            root.Register<IAlpha, AlphaService>();
            root.Register<IBeta, BetaService>();
            root.Register<AutoWiredConsumer>();
            root.RegisterInstance<IEventBus>(new EventBus(), ownsLifetime: true);

            Core.OverrideForTest(root);
            try
            {
                var consumer = Core.Get<AutoWiredConsumer>();
                Assert.IsNotNull(consumer);
                Assert.IsNotNull(consumer.Alpha);
                Assert.IsNotNull(consumer.Beta);
                Assert.AreEqual("default", consumer.OptionalLabel);
                Assert.IsNotNull(Core.Events);

                // Verify Core.Create<T>() instantiates non-registered classes with auto-wired constructor
                var transient = Core.Create<AutoWiredConsumer>();
                Assert.IsNotNull(transient);
                Assert.AreNotSame(consumer, transient);
                Assert.AreSame(consumer.Alpha, transient.Alpha);
            }
            finally
            {
                Core.OverrideForTest(null);
            }
        }

        [Test]
        public void UIRootConfig_ComputeStrictMatch_OnlyReturns0Or1_AndHandlesIPad()
        {
            // Portrait (1080x1920): tall phone -> 0 (Width), iPad 4:3 -> 1 (Height)
            var portrait = UIRootConfig.PortraitOverlay;
            Assert.AreEqual(0f, portrait.ComputeStrictMatch(1080, 2400, out bool phoneP));
            Assert.IsFalse(phoneP);
            Assert.AreEqual(1f, portrait.ComputeStrictMatch(768, 1024, out bool ipadP));
            Assert.IsTrue(ipadP);

            // Landscape (1920x1080): wide phone -> 1 (Height), iPad 4:3 -> 0 (Width)
            var landscape = UIRootConfig.LandscapeOverlay;
            Assert.AreEqual(1f, landscape.ComputeStrictMatch(2400, 1080, out bool phoneL));
            Assert.IsFalse(phoneL);
            Assert.AreEqual(0f, landscape.ComputeStrictMatch(1024, 768, out bool ipadL));
            Assert.IsTrue(ipadL);
        }

        private sealed class SampleConfigRecord : IConfigRecord<string>
        {
            public string Id { get; set; }
            public int Power { get; set; }
        }

        [Test]
        public void ConfigRepository_LoadsFromJson_AndResolvesRecordsCleanly()
        {
            var repo = new ConfigRepository<string, SampleConfigRecord>();
            int loaded = repo.LoadFromJson("[{\"Id\":\"sword\",\"Power\":45},{\"Id\":\"bow\",\"Power\":30}]");

            Assert.AreEqual(2, loaded);
            Assert.AreEqual(2, repo.Count);
            Assert.IsTrue(repo.Contains("sword"));
            Assert.IsTrue(repo.TryGet("bow", out var bow));
            Assert.AreEqual(30, bow.Power);
            Assert.AreEqual(45, repo.GetOrThrow("sword").Power);
        }

        [Test]
        public void AsyncStateMachine_TransitionsCleanly()
        {
            var fsm = new AsyncStateMachine();
            var s1 = new DummyState();
            var s2 = new DummyState();
            fsm.AddState(s1);
            fsm.AddState(s2);

            fsm.ChangeStateAsync<DummyState>().GetAwaiter().GetResult();
            Assert.IsTrue(s1.Entered || s2.Entered);
        }

        private sealed class FailingState : IState
        {
            public readonly UniTaskCompletionSource Gate = new();
            public UniTask EnterAsync(CancellationToken ct) => Gate.Task;
            public UniTask ExitAsync(CancellationToken ct) => UniTask.CompletedTask;
        }

        [Test]
        public void AsyncStateMachine_RunsQueuedTransition_WhenTheCurrentOneFails()
        {
            var fsm = new AsyncStateMachine();
            var failing = new FailingState();
            var dummy = new DummyState();
            fsm.AddState(failing);
            fsm.AddState(dummy);

            var first = fsm.ChangeStateAsync<FailingState>();
            var queued = fsm.ChangeStateAsync<DummyState>();
            failing.Gate.TrySetException(new InvalidOperationException("enter failed"));

            Assert.Throws<InvalidOperationException>(() => first.GetAwaiter().GetResult());
            queued.GetAwaiter().GetResult();
            Assert.AreSame(dummy, fsm.CurrentState);
            Assert.IsFalse(fsm.IsTransitioning);
        }

        private struct PingEvent : IEvent { }

        [Test]
        public void EventBus_PublishAsync_IsNotDisturbedByAnotherPublishWhileAwaiting()
        {
            var bus = new EventBus();
            var gate = new UniTaskCompletionSource();
            int firstHits = 0, secondHits = 0;
            var first = bus.SubscribeAsync<PingEvent>((_, __) => ++firstHits == 1 ? gate.Task : UniTask.CompletedTask);
            bus.SubscribeAsync<PingEvent>((_, __) => { secondHits++; return UniTask.CompletedTask; });

            var publish = bus.PublishAsync(new PingEvent());
            first.Dispose();
            bus.Publish(new PingEvent()); // reaches only the second handler, and rebuilds the shared handler snapshot
            Assert.AreEqual(1, secondHits);

            gate.TrySetResult();
            publish.GetAwaiter().GetResult();
            Assert.AreEqual(2, secondHits, "The awaited publish must still reach the second handler.");
        }

        [Test]
        public void EventBus_Publish_ReachesEveryHandler_WhenOneUnsubscribesAndPublishesAgain()
        {
            var bus = new EventBus();
            int secondHits = 0;
            IDisposable first = null;
            first = bus.Subscribe<PingEvent>(_ =>
            {
                first.Dispose();
                bus.Publish(new PingEvent());
            });
            bus.Subscribe<PingEvent>(_ => secondHits++);

            bus.Publish(new PingEvent());

            Assert.AreEqual(2, secondHits, "Once for the inner and once for the outer publish.");
        }

        private sealed class DummyState : IState
        {
            public bool Entered;
            public UniTask EnterAsync(CancellationToken ct) { Entered = true; return UniTask.CompletedTask; }
            public UniTask ExitAsync(CancellationToken ct) => UniTask.CompletedTask;
        }
    }
}
