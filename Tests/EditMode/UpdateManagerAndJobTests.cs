using System.Collections.Generic;
using GameCore.Kernel;
using GameCore.Kernel.Jobs;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;

namespace GameCore.Tests
{
    public sealed class UpdateManagerAndJobTests
    {
        private readonly List<GameObject> _created = new();

        private struct SampleData
        {
            public float Value;
            public float Rate;
        }

        private struct SampleParallelJob : IParallelDataJob<SampleData>
        {
            public NativeArray<SampleData> Data;
            public float DeltaTime;

            public void Prepare(NativeArray<SampleData> data, int count, float deltaTime)
            {
                Data = data;
                DeltaTime = deltaTime;
            }

            public void Execute(int index)
            {
                var d = Data[index];
                d.Value += d.Rate * DeltaTime;
                Data[index] = d;
            }
        }

        private sealed class DummyManagedMover : ManagedBehaviour, ITickable
        {
            public float AccumulatedDt;
            public void Tick(float deltaTime) => AccumulatedDt += deltaTime;
            public void SimulateEnable() => OnEnable();
            public void SimulateDisable() => OnDisable();
        }

        [TearDown]
        public void TearDown()
        {
            JobUpdateRegistry.DisposeAll();
            Core.OverrideForTest(null);
            for (int i = 0; i < _created.Count; i++)
            {
                if (_created[i] != null)
                    Object.DestroyImmediate(_created[i]);
            }
            _created.Clear();
        }

        [Test]
        public void TickRunner_GroupPauseAndBulletTime_IsolateChannelsIndependently()
        {
            var runner = new TickRunner();
            float playerDt = 0f;
            float enemyDt = 0f;
            float cameraDt = 0f;

            using var subP = runner.SubscribeUpdate(dt => playerDt += dt, TickGroup.Player);
            using var subE = runner.SubscribeUpdate(dt => enemyDt += dt, TickGroup.Enemy);
            using var subC = runner.SubscribeUpdate(dt => cameraDt += dt, TickGroup.Camera);

            // Bullet-Time: Enemy at 0.2x, Player at 1.0x
            runner.SetGroupTimeScale(TickGroup.Enemy, 0.2f);
            runner.Tick(1f, 1f);

            Assert.AreEqual(1.0f, playerDt, 0.0001f);
            Assert.AreEqual(0.2f, enemyDt, 0.0001f);
            Assert.AreEqual(1.0f, cameraDt, 0.0001f);

            // Cutscene: Pause Player & Enemy while Camera continues running
            runner.SetGroupPaused(TickGroup.Player, true);
            runner.SetGroupPaused(TickGroup.Enemy, true);
            runner.Tick(1f, 1f);

            Assert.AreEqual(1.0f, playerDt, 0.0001f);
            Assert.AreEqual(0.2f, enemyDt, 0.0001f);
            Assert.AreEqual(2.0f, cameraDt, 0.0001f);

            runner.Dispose();
        }

        [Test]
        public void TickRunner_EveryAndEveryFrames_FireAtExactIntervalsAndDisposeCleanly()
        {
            var runner = new TickRunner();
            int timeHits = 0;
            int frameHits = 0;

            var subTime = runner.Every(0.25f, _ => timeHits++, unscaled: false, TickGroup.Gameplay);
            var subFrame = runner.EveryFrames(3, _ => frameHits++, unscaled: true);

            for (int f = 0; f < 6; f++)
                runner.Tick(0.1f, 0.1f); // total 0.6s -> 2 hits at 0.25s & 0.50s; 6 frames -> 2 hits at frame 3 & 6

            Assert.AreEqual(2, timeHits);
            Assert.AreEqual(2, frameHits);

            subTime.Dispose();
            subFrame.Dispose();
            Assert.AreEqual(0, runner.IntervalTaskCount);

            for (int f = 0; f < 6; f++)
                runner.Tick(0.1f, 0.1f);

            Assert.AreEqual(2, timeHits);
            Assert.AreEqual(2, frameHits);
            runner.Dispose();
        }

        [Test]
        public void TickRunner_Every_ReportsTimesThatAddUpToTheRealTime()
        {
            using var runner = new TickRunner();
            float reported = 0f;
            runner.Every(0.25f, dt => reported += dt, unscaled: false, TickGroup.Gameplay);

            for (int f = 0; f < 101; f++)
                runner.Tick(0.1f, 0.1f); // 10.1s

            Assert.That(reported, Is.InRange(9.85f - 0.01f, 10.1f + 0.01f), "Only the not yet reported remainder may be missing.");
        }

        [Test]
        public void ManagedBehaviour_AutoRegistersOnEnableAndUnregistersOnDisable()
        {
            var runner = new TickRunner();
            var container = new ServiceContainer(runner);
            container.RegisterInstance<ITickService>(runner, ownsLifetime: false);
            Core.OverrideForTest(container);

            var go = new GameObject("PooledEnemy");
            _created.Add(go);
            var mover = go.AddComponent<DummyManagedMover>();
            mover.SimulateEnable(); // Unity EditMode does not auto-fire OnEnable on runtime MonoBehaviours

            Assert.IsTrue(mover.IsRegisteredForTick);
            Assert.AreEqual(1, runner.TickableCount);

            runner.Tick(0.5f, 0.5f);
            Assert.AreEqual(0.5f, mover.AccumulatedDt, 0.0001f);

            // Simulate return to pool
            mover.SimulateDisable();
            Assert.IsFalse(mover.IsRegisteredForTick);
            Assert.AreEqual(0, runner.TickableCount);

            runner.Tick(0.5f, 0.5f);
            Assert.AreEqual(0.5f, mover.AccumulatedDt, 0.0001f);

            // Simulate rent from pool
            mover.SimulateEnable();
            Assert.IsTrue(mover.IsRegisteredForTick);
            runner.Tick(0.25f, 0.25f);
            Assert.AreEqual(0.75f, mover.AccumulatedDt, 0.0001f);

            runner.Dispose();
        }

        [Test]
        public void DataJobUpdateManager_RunsParallelAcross1000EntriesAndSwapBackRemovesCleanly()
        {
            using var mgr = new DataJobUpdateManager<SampleData, SampleParallelJob>(initialCapacity: 64, batchSize: 32);

            const int total = 1000;
            var handles = new JobEntryHandle[total];
            for (int i = 0; i < total; i++)
                handles[i] = mgr.Register(new SampleData { Value = 0f, Rate = i + 1f });

            Assert.AreEqual(total, mgr.Count);

            // Remove middle entry (O(1) swap-back) and verify last entry's handle stays valid!
            Assert.IsTrue(mgr.Unregister(handles[500]));
            Assert.IsFalse(mgr.Unregister(handles[500])); // double-unregister is safe no-op
            Assert.AreEqual(total - 1, mgr.Count);

            mgr.Tick(0.5f);
            mgr.LateTick(0.5f);

            Assert.IsFalse(mgr.TryGetData(handles[500], out _));
            Assert.IsTrue(mgr.TryGetData(handles[0], out var first));
            Assert.IsTrue(mgr.TryGetData(handles[total - 1], out var last));
            Assert.AreEqual(0.5f, first.Value, 0.001f);
            Assert.AreEqual(total * 0.5f, last.Value, 0.01f);
        }

        [Test]
        public void TransformJobUpdateManager_Moves500TransformsInParallelWithSwapBackRemoval()
        {
            var runner = new TickRunner();
            using var mgr = new TransformJobUpdateManager<LinearMoveJobData, LinearMoveTransformJob>(initialCapacity: 64, tickGroup: TickGroup.Enemy);
            runner.Register(mgr);

            const int count = 500;
            var transforms = new Transform[count];
            var handles = new JobEntryHandle[count];

            for (int i = 0; i < count; i++)
            {
                var go = new GameObject($"Bullet_{i}");
                _created.Add(go);
                transforms[i] = go.transform;
                handles[i] = mgr.Register(go.transform, new LinearMoveJobData
                {
                    LinearVelocity = new Vector3(0f, 0f, i + 1f),
                    LocalSpace = 0
                });
            }

            // Swap-back remove index 100 before ticking
            Assert.IsTrue(mgr.Unregister(handles[100]));
            Assert.AreEqual(count - 1, mgr.Count);

            // Apply Bullet-Time 0.5x on Enemy group
            runner.SetGroupTimeScale(TickGroup.Enemy, 0.5f);
            runner.Tick(2f, 2f);     // Schedules IJobParallelForTransform with effective dt = 1.0f
            runner.LateTick(2f);     // Completes job

            Assert.AreEqual(0f, transforms[100].position.z, 0.001f); // Unregistered did not move
            Assert.AreEqual(1f, transforms[0].position.z, 0.001f);
            Assert.AreEqual(count, transforms[count - 1].position.z, 0.01f);

            runner.Unregister(mgr);
            runner.Dispose();
        }
    }
}
