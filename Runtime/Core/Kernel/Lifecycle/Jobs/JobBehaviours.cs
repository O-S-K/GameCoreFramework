using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Jobs;

namespace GameCore.Kernel.Jobs
{
    /// <summary>
    /// Tracks active singleton JobUpdateManagers and guarantees leak-free NativeArray / TransformAccessArray disposal
    /// on Application.quitting and Domain Reload.
    /// </summary>
    public static class JobUpdateRegistry
    {
        private readonly struct RegistryKey : IEquatable<RegistryKey>
        {
            public readonly Type ManagerType;
            public readonly TickGroup Group;

            public RegistryKey(Type managerType, TickGroup group)
            {
                ManagerType = managerType;
                Group = group;
            }

            public bool Equals(RegistryKey other) => ManagerType == other.ManagerType && Group == other.Group;
            public override bool Equals(object obj) => obj is RegistryKey other && Equals(other);
            public override int GetHashCode() => unchecked(((ManagerType != null ? ManagerType.GetHashCode() : 0) * 397) ^ (int)Group);
        }

        private static readonly List<IDisposable> ActiveManagers = new List<IDisposable>(16);
        private static readonly Dictionary<RegistryKey, object> ManagerByKey = new Dictionary<RegistryKey, object>(16);
        private static bool _hookedQuitting;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            DisposeAll();
            _hookedQuitting = false;
        }

        public static TransformJobUpdateManager<TData, TJob> GetOrCreateTransformManager<TData, TJob>(
            TickGroup tickGroup = TickGroup.Gameplay,
            int initialCapacity = 128)
            where TData : unmanaged
            where TJob : struct, ITransformDataJob<TData>
        {
            EnsureQuitHook();
            var key = new RegistryKey(typeof(TransformJobUpdateManager<TData, TJob>), tickGroup);
            if (ManagerByKey.TryGetValue(key, out object existing))
            {
                var typed = (TransformJobUpdateManager<TData, TJob>)existing;
                if (!typed.IsDisposed) return typed;
            }

            var created = new TransformJobUpdateManager<TData, TJob>(initialCapacity, tickGroup);
            ManagerByKey[key] = created;
            ActiveManagers.Add(created);
            UpdateManagerHub.Register(created);
            return created;
        }

        public static DataJobUpdateManager<TData, TJob> GetOrCreateDataManager<TData, TJob>(
            TickGroup tickGroup = TickGroup.Gameplay,
            int initialCapacity = 128,
            int batchSize = 32)
            where TData : unmanaged
            where TJob : struct, IParallelDataJob<TData>
        {
            EnsureQuitHook();
            var key = new RegistryKey(typeof(DataJobUpdateManager<TData, TJob>), tickGroup);
            if (ManagerByKey.TryGetValue(key, out object existing))
            {
                var typed = (DataJobUpdateManager<TData, TJob>)existing;
                if (!typed.IsDisposed) return typed;
            }

            var created = new DataJobUpdateManager<TData, TJob>(initialCapacity, batchSize, tickGroup);
            ManagerByKey[key] = created;
            ActiveManagers.Add(created);
            UpdateManagerHub.Register(created);
            return created;
        }

        public static void DisposeAll()
        {
            for (int i = ActiveManagers.Count - 1; i >= 0; i--)
            {
                var mgr = ActiveManagers[i];
                if (mgr != null)
                {
                    UpdateManagerHub.Unregister(mgr);
                    mgr.Dispose();
                }
            }
            ActiveManagers.Clear();
            ManagerByKey.Clear();
        }

        private static void EnsureQuitHook()
        {
            if (_hookedQuitting) return;
            _hookedQuitting = true;
            Application.quitting -= DisposeAll;
            Application.quitting += DisposeAll;
        }
    }

    /// <summary>
    /// Base MonoBehaviour for multi-threaded Transform updates via C# Job System (inspired by gilzoide's AJobBehaviour).
    /// - Declares ZERO Update() methods.
    /// - Auto-registers Transform + InitialJobData on OnEnable() and auto-unregisters O(1) swap-back on OnDisable() / OnDestroy().
    /// - 100% Object Pool safe.
    /// </summary>
    public abstract class JobTransformBehaviour<TData, TJob> : MonoBehaviour
        where TData : unmanaged
        where TJob : struct, ITransformDataJob<TData>
    {
        [SerializeField] private TickGroup _tickGroup = TickGroup.Gameplay;

        private TransformJobUpdateManager<TData, TJob> _manager;
        private JobEntryHandle _handle = JobEntryHandle.Invalid;

        protected abstract TData InitialJobData { get; }
        public bool IsRegisteredInJob => _handle.IsValid;

        protected virtual void OnEnable()
        {
            _manager = JobUpdateRegistry.GetOrCreateTransformManager<TData, TJob>(_tickGroup);
            _handle = _manager.Register(transform, InitialJobData);
            OnJobRegistered();
        }

        protected virtual void OnDisable()
        {
            OnJobUnregistering();
            UnregisterInternal();
        }

        protected virtual void OnDestroy()
        {
            UnregisterInternal();
        }

        protected virtual void OnJobRegistered() { }
        protected virtual void OnJobUnregistering() { }

        public bool UpdateJobData(in TData data)
        {
            return _manager != null && !_manager.IsDisposed && _handle.IsValid && _manager.SetData(_handle, data);
        }

        public bool TryGetJobData(out TData data)
        {
            if (_manager != null && !_manager.IsDisposed && _handle.IsValid)
                return _manager.TryGetData(_handle, out data);
            data = default;
            return false;
        }

        private void UnregisterInternal()
        {
            if (_manager != null && !_manager.IsDisposed && _handle.IsValid)
                _manager.Unregister(_handle);
            _handle = JobEntryHandle.Invalid;
            _manager = null;
        }
    }

    // =========================================================================
    // READY-TO-USE MULTI-THREADED TRANSFORM JOBS & COMPONENTS
    // =========================================================================

    public struct LinearMoveJobData
    {
        public Vector3 LinearVelocity;
        public Vector3 AngularVelocityDeg;
        /// <summary>0 = World space, 1 = Local space (blittable byte for strict Burst/Jobs safety).</summary>
        public byte LocalSpace;
    }

    public struct LinearMoveTransformJob : ITransformDataJob<LinearMoveJobData>
    {
        [ReadOnly] public NativeArray<LinearMoveJobData> Data;
        public float DeltaTime;

        public void Prepare(NativeArray<LinearMoveJobData> data, float deltaTime)
        {
            Data = data;
            DeltaTime = deltaTime;
        }

        public void Execute(int index, TransformAccess transform)
        {
            LinearMoveJobData d = Data[index];
            bool local = d.LocalSpace != 0;
            if (d.LinearVelocity.sqrMagnitude > 0f)
            {
                if (local)
                    transform.localPosition += d.LinearVelocity * DeltaTime;
                else
                    transform.position += d.LinearVelocity * DeltaTime;
            }

            if (d.AngularVelocityDeg.sqrMagnitude > 0f)
            {
                Quaternion deltaRot = Quaternion.Euler(d.AngularVelocityDeg * DeltaTime);
                if (local)
                    transform.localRotation = transform.localRotation * deltaRot;
                else
                    transform.rotation = deltaRot * transform.rotation;
            }
        }
    }

    /// <summary>
    /// Drop-in multi-threaded mover/rotator (moves thousands of bullets, debris, or props in parallel on worker threads).
    /// </summary>
    [AddComponentMenu("GameCore/Jobs/Job Linear Mover")]
    public sealed class JobLinearMover : JobTransformBehaviour<LinearMoveJobData, LinearMoveTransformJob>
    {
        [SerializeField] private Vector3 _linearVelocity = Vector3.forward;
        [SerializeField] private Vector3 _angularVelocityDeg = Vector3.zero;
        [SerializeField] private bool _localSpace = false;

        protected override LinearMoveJobData InitialJobData => new LinearMoveJobData
        {
            LinearVelocity = _linearVelocity,
            AngularVelocityDeg = _angularVelocityDeg,
            LocalSpace = (byte)(_localSpace ? 1 : 0)
        };

        public void SetVelocity(Vector3 linearVelocity, Vector3 angularVelocityDeg = default, bool localSpace = false)
        {
            _linearVelocity = linearVelocity;
            _angularVelocityDeg = angularVelocityDeg;
            _localSpace = localSpace;
            UpdateJobData(InitialJobData);
        }
    }

    public struct BobSpinJobData
    {
        public Vector3 BasePosition;
        public float BobAmplitude;
        public float BobFrequency;
        public float SpinSpeedDeg;
        public float Elapsed;
    }

    public struct BobSpinTransformJob : ITransformDataJob<BobSpinJobData>
    {
        public NativeArray<BobSpinJobData> Data;
        public float DeltaTime;

        public void Prepare(NativeArray<BobSpinJobData> data, float deltaTime)
        {
            Data = data;
            DeltaTime = deltaTime;
        }

        public void Execute(int index, TransformAccess transform)
        {
            BobSpinJobData d = Data[index];
            d.Elapsed += DeltaTime;
            Data[index] = d;

            if (d.BobAmplitude > 0.0001f)
            {
                Vector3 pos = d.BasePosition;
                pos.y += Mathf.Sin(d.Elapsed * d.BobFrequency) * d.BobAmplitude;
                transform.position = pos;
            }

            if (Mathf.Abs(d.SpinSpeedDeg) > 0.001f)
            {
                transform.rotation = transform.rotation * Quaternion.Euler(0f, d.SpinSpeedDeg * DeltaTime, 0f);
            }
        }
    }

    /// <summary>
    /// Drop-in multi-threaded collectible bob &amp; spin animator (ideal for hundreds/thousands of coins, XP gems, pickups).
    /// </summary>
    [AddComponentMenu("GameCore/Jobs/Job Bob And Spinner")]
    public sealed class JobBobAndSpinner : JobTransformBehaviour<BobSpinJobData, BobSpinTransformJob>
    {
        [SerializeField] private float _bobAmplitude = 0.25f;
        [SerializeField] private float _bobFrequency = 3.2f;
        [SerializeField] private float _spinSpeedDeg = 90f;

        protected override BobSpinJobData InitialJobData => new BobSpinJobData
        {
            BasePosition = transform.position,
            BobAmplitude = _bobAmplitude,
            BobFrequency = _bobFrequency,
            SpinSpeedDeg = _spinSpeedDeg,
            Elapsed = 0f
        };

        public void Configure(float bobAmplitude, float bobFrequency, float spinSpeedDeg, Vector3 basePosition)
        {
            _bobAmplitude = bobAmplitude;
            _bobFrequency = bobFrequency;
            _spinSpeedDeg = spinSpeedDeg;
            UpdateJobData(new BobSpinJobData
            {
                BasePosition = basePosition,
                BobAmplitude = _bobAmplitude,
                BobFrequency = _bobFrequency,
                SpinSpeedDeg = _spinSpeedDeg,
                Elapsed = 0f
            });
        }
    }
}
