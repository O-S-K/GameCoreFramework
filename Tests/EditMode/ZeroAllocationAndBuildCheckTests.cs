using System;
using GameCore.Abstractions;
using GameCore.Editor.Storage;
using GameCore.Kernel;
using GameCore.Pooling;
using NUnit.Framework;

namespace GameCore.Tests
{
    /// <summary>
    /// Guards the framework's "zero GC on the hot path" promises with numbers instead of comments.
    /// Each case runs many iterations and fails if the average cost reaches a couple of bytes per call:
    /// far below the smallest possible managed allocation (a boxed value or delegate is 24+ bytes), yet
    /// tolerant of the runtime handing out memory in whole allocation-buffer chunks.
    /// </summary>
    public sealed class ZeroAllocationAndBuildCheckTests
    {
        private const int Iterations = 20000;
        private const long MaxBytesTotal = 32 * 1024; // < 2 bytes per iteration

        private struct DamageEvent : IEvent
        {
            public int Amount;
        }

        private sealed class Enemy : ISwapBackItem
        {
            public int SwapIndex { get; set; } = -1;
        }

        private interface IGreeter { int Calls { get; set; } }
        private sealed class Greeter : IGreeter { public int Calls { get; set; } }

        private static long Measure(Action warmUp, Action body)
        {
            warmUp();
            GC.Collect();
            long before = GC.GetAllocatedBytesForCurrentThread();
            body();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        private static void AssertNoGarbage(long bytes, string what)
        {
            Assert.LessOrEqual(bytes, MaxBytesTotal,
                $"{what} allocated {bytes} bytes over {Iterations} iterations ({bytes / (double)Iterations:F2} bytes/call); expected none.");
        }

        [Test]
        public void Measurement_DetectsRealAllocations()
        {
            // Sanity check for the guard itself: if the runtime's allocation counter did not work, every test below would pass vacuously.
            object sink = null;
            void Run()
            {
                for (int i = 0; i < Iterations; i++)
                    sink = new Enemy();
            }

            long bytes = Measure(Run, Run);

            Assert.IsNotNull(sink);
            Assert.Greater(bytes, MaxBytesTotal, "Allocating 20000 objects must be visible to the allocation counter.");
        }

        [Test]
        public void EventBus_PublishStructToSubscribers_AllocatesNothing()
        {
            var bus = new EventBus();
            int total = 0;
            using var a = bus.Subscribe<DamageEvent>(e => total += e.Amount);
            using var b = bus.Subscribe<DamageEvent>(e => total += e.Amount);
            using var c = bus.Subscribe<DamageEvent>(e => total += e.Amount);

            void Run()
            {
                for (int i = 0; i < Iterations; i++)
                    bus.Publish(new DamageEvent { Amount = 1 });
            }

            long bytes = Measure(Run, Run);

            Assert.AreEqual(Iterations * 2 * 3, total);
            AssertNoGarbage(bytes, "EventBus.Publish");
        }

        [Test]
        public void SwapBackList_AddAndRemove_AllocatesNothingOnceWarm()
        {
            var list = new SwapBackList<Enemy>(64);
            var enemies = new Enemy[32];
            for (int i = 0; i < enemies.Length; i++) enemies[i] = new Enemy();

            void Run()
            {
                for (int i = 0; i < Iterations; i++)
                {
                    Enemy e = enemies[i & 31];
                    if (!list.Add(e)) list.Remove(e);
                }
            }

            AssertNoGarbage(Measure(Run, Run), "SwapBackList Add/Remove");
        }

        [Test]
        public void ServiceContainer_ResolveSingleton_AllocatesNothing()
        {
            using var container = new ServiceContainer();
            container.RegisterInstance<IGreeter>(new Greeter());

            void Run()
            {
                for (int i = 0; i < Iterations; i++)
                    container.Resolve<IGreeter>().Calls++;
            }

            AssertNoGarbage(Measure(Run, Run), "ServiceContainer.Resolve<T>");
        }

        [Test]
        public void Core_Get_AllocatesNothingOnceCached()
        {
            using var root = new ServiceContainer();
            root.RegisterInstance<IGreeter>(new Greeter());
            Core.OverrideForTest(root);
            try
            {
                void Run()
                {
                    for (int i = 0; i < Iterations; i++)
                        Core.Get<IGreeter>().Calls++;
                }

                AssertNoGarbage(Measure(Run, Run), "Core.Get<T>");
            }
            finally
            {
                Core.OverrideForTest(null);
            }
        }

        [Test]
        public void ObjectPool_RentAndReturn_AllocatesNothingOnceWarm()
        {
            using var pool = new ObjectPool<Enemy>(() => new Enemy());

            void Run()
            {
                for (int i = 0; i < Iterations; i++)
                {
                    Enemy e = pool.Rent();
                    pool.Return(e);
                }
            }

            AssertNoGarbage(Measure(Run, Run), "ObjectPool Rent/Return");
        }

        [TestCase("  _encryptionKey: my-secret", true)]
        [TestCase("  _encryptionKey: \"quoted secret\"", true)]
        [TestCase("  _encryptionKey: ", false)]
        [TestCase("  _encryptionKey:", false)]
        [TestCase("  _encryptionKey: ''", false)]
        [TestCase("  _encryptSaves: 1\n  _otherField: abc", false)]
        public void SaveKeyBuildCheck_DetectsOnlyNonEmptySerializedKeys(string yamlLine, bool expected)
        {
            string yaml = "MonoBehaviour:\n  m_Enabled: 1\n" + yamlLine + "\n  _autoSaveInterval: 5\n";
            Assert.AreEqual(expected, SaveKeyBuildCheck.ContainsSerializedKey(yaml));
        }
    }
}
