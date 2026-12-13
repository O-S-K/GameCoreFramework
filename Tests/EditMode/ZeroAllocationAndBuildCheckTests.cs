using System;
using GameCore.Abstractions;
using GameCore.Editor.Storage;
using GameCore.Kernel;
using GameCore.Pooling;
using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace GameCore.Tests
{
    /// <summary>
    /// Guards the framework's "zero GC on the hot path" promises with a measurement instead of a comment.
    /// Uses Unity Test Framework's <c>Is.Not.AllocatingGCMemory()</c>, which counts real GC.Alloc samples on the calling
    /// thread: a single boxed value or delegate inside the measured loop fails the test. (GC.GetAllocatedBytesForCurrentThread
    /// always reports 0 on Unity's Mono, so it cannot be used for this.)
    /// </summary>
    public sealed class ZeroAllocationAndBuildCheckTests
    {
        private const int Iterations = 2000;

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

        /// <summary>Runs the body once to warm caches and JIT, then asserts that running it again allocates nothing.</summary>
        private static void AssertNoGarbage(TestDelegate body, string what)
        {
            body();
            Assert.That(body, Is.Not.AllocatingGCMemory(), what + " allocated managed memory on a warm path.");
        }

        [Test]
        public void Measurement_DetectsRealAllocations()
        {
            // Sanity check for the guard itself: if the counter did not work, every test below would pass vacuously.
            object sink = null;
            Assert.That(() => { sink = new Enemy(); }, Is.AllocatingGCMemory());
            Assert.IsNotNull(sink);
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

            AssertNoGarbage(Run, "EventBus.Publish");

            Assert.AreEqual(Iterations * 2 * 3, total);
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

            AssertNoGarbage(Run, "SwapBackList Add/Remove");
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

            AssertNoGarbage(Run, "ServiceContainer.Resolve<T>");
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

                AssertNoGarbage(Run, "Core.Get<T>");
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

            AssertNoGarbage(Run, "ObjectPool Rent/Return");
        }

        [TestCase("  _encryptionKey: my-secret", true)]
        [TestCase("  _encryptionKey: \"quoted secret\"", true)]
        [TestCase("  _encryptionKey: ", false)]
        [TestCase("  _encryptionKey:", false)]
        [TestCase("  _encryptionKey: ''", false)]
        [TestCase("  _encryptionPassphrase: installer-secret", true)]
        [TestCase("  _encryptionPassphrase: ", false)]
        [TestCase("  _encryptSaves: 1\n  _otherField: abc", false)]
        public void SaveKeyBuildCheck_DetectsOnlyNonEmptySerializedKeys(string yamlLine, bool expected)
        {
            string yaml = "MonoBehaviour:\n  m_Enabled: 1\n" + yamlLine + "\n  _autoSaveInterval: 5\n";
            Assert.AreEqual(expected, SaveKeyBuildCheck.ContainsSerializedKey(yaml));
        }
    }
}
