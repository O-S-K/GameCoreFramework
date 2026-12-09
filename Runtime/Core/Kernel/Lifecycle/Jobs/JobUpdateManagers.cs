using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Jobs;

namespace GameCore.Kernel.Jobs
{
    /// <summary>
    /// Stable O(1) handle referencing a registered entry inside a DataJobUpdateManager or TransformJobUpdateManager.
    /// Remains valid even when other entries are removed via swap-back.
    /// </summary>
    public readonly struct JobEntryHandle : IEquatable<JobEntryHandle>
    {
        internal readonly int Id;
        internal readonly uint Generation;

        public static readonly JobEntryHandle Invalid = new JobEntryHandle(-1, 0);

        internal JobEntryHandle(int id, uint generation)
        {
            Id = id;
            Generation = generation;
        }

        public bool IsValid => Id >= 0 && Generation != 0;
        public bool Equals(JobEntryHandle other) => Id == other.Id && Generation == other.Generation;
        public override bool Equals(object obj) => obj is JobEntryHandle other && Equals(other);
        public override int GetHashCode() => unchecked((Id * 397) ^ (int)Generation);
        public static bool operator ==(JobEntryHandle a, JobEntryHandle b) => a.Equals(b);
        public static bool operator !=(JobEntryHandle a, JobEntryHandle b) => !a.Equals(b);
    }

    /// <summary>
    /// Contract for parallel data-only jobs managed by DataJobUpdateManager.
    /// </summary>
    public interface IParallelDataJob<TData> : IJobParallelFor
        where TData : unmanaged
    {
        void Prepare(NativeArray<TData> data, int count, float deltaTime);
    }

    /// <summary>
    /// Contract for parallel Transform jobs managed by TransformJobUpdateManager.
    /// Runs across worker threads via TransformAccessArray without requiring Unity ECS.
    /// </summary>
    public interface ITransformDataJob<TData> : IJobParallelForTransform
        where TData : unmanaged
    {
        void Prepare(NativeArray<TData> data, float deltaTime);
    }

    /// <summary>
    /// Multi-threaded C# Job System update manager for pure unmanaged struct data (IJobParallelFor).
    /// - Schedules on worker threads in Tick() (Update) and completes in LateTick() (LateUpdate) for true frame overlap.
    /// - O(1) swap-back Register/Unregister with stable JobEntryHandle IDs.
    /// - Zero per-frame GC allocations; respects TickGroup Pause &amp; TimeScale.
    /// </summary>
    public sealed class DataJobUpdateManager<TData, TJob> : ITickable, ILateTickable, ITickGrouped, IPrioritized, IDisposable
        where TData : unmanaged
        where TJob : struct, IParallelDataJob<TData>
    {
        private NativeArray<TData> _data;
        private int[] _slotToId;
        private int[] _idToSlot;
        private uint[] _idGenerations;
        private readonly Stack<int> _freeIds;

        private int _count;
        private int _nextId;
        private uint _generationCounter = 1;
        private readonly int _batchSize;
        private bool _hasPendingJob;
        private JobHandle _pendingHandle;
        private bool _disposed;

        public TickGroup TickGroup { get; set; }
        public int Priority { get; set; }
        public int Count => _count;
        public bool IsDisposed => _disposed;

        public DataJobUpdateManager(
            int initialCapacity = 128,
            int batchSize = 32,
            TickGroup tickGroup = TickGroup.Gameplay,
            int priority = 0)
        {
            int cap = Mathf.Max(8, initialCapacity);
            _batchSize = Mathf.Max(1, batchSize);
            TickGroup = tickGroup;
            Priority = priority;

            _data = new NativeArray<TData>(cap, Allocator.Persistent);
            _slotToId = new int[cap];
            _idToSlot = new int[cap];
            _idGenerations = new uint[cap];
            for (int i = 0; i < cap; i++) _idToSlot[i] = -1;
            _freeIds = new Stack<int>(cap);
        }

        public JobEntryHandle Register(in TData initialData)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DataJobUpdateManager<TData, TJob>));
            CompleteNow();

            int id = AllocateId();
            EnsureSlotCapacity(_count + 1);

            int slot = _count++;
            _data[slot] = initialData;
            _slotToId[slot] = id;
            _idToSlot[id] = slot;

            uint gen = ++_generationCounter;
            if (gen == 0) gen = ++_generationCounter;
            _idGenerations[id] = gen;

            return new JobEntryHandle(id, gen);
        }

        public bool Unregister(JobEntryHandle handle)
        {
            if (_disposed || !TryResolveSlot(handle, out int slot)) return false;
            CompleteNow();

            int lastSlot = --_count;
            if (slot != lastSlot)
            {
                int movedId = _slotToId[lastSlot];
                _data[slot] = _data[lastSlot];
                _slotToId[slot] = movedId;
                _idToSlot[movedId] = slot;
            }

            _idToSlot[handle.Id] = -1;
            _idGenerations[handle.Id] = 0;
            _freeIds.Push(handle.Id);
            return true;
        }

        public bool TryGetData(JobEntryHandle handle, out TData value)
        {
            if (_disposed || !TryResolveSlot(handle, out int slot))
            {
                value = default;
                return false;
            }
            CompleteNow();
            value = _data[slot];
            return true;
        }

        public bool SetData(JobEntryHandle handle, in TData value)
        {
            if (_disposed || !TryResolveSlot(handle, out int slot)) return false;
            CompleteNow();
            _data[slot] = value;
            return true;
        }

        public void Tick(float deltaTime)
        {
            if (_disposed || _count == 0 || deltaTime <= 0f) return;
            CompleteNow();

            var job = default(TJob);
            job.Prepare(_data, _count, deltaTime);
            _pendingHandle = job.Schedule(_count, _batchSize);
            _hasPendingJob = true;
        }

        public void LateTick(float deltaTime)
        {
            CompleteNow();
        }

        public void CompleteNow()
        {
            if (!_hasPendingJob) return;
            _pendingHandle.Complete();
            _hasPendingJob = false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            CompleteNow();
            _disposed = true;
            _count = 0;

            if (_data.IsCreated)
                _data.Dispose();
        }

        private bool TryResolveSlot(JobEntryHandle handle, out int slot)
        {
            if (handle.IsValid && handle.Id < _idToSlot.Length && _idGenerations[handle.Id] == handle.Generation)
            {
                slot = _idToSlot[handle.Id];
                return slot >= 0 && slot < _count;
            }
            slot = -1;
            return false;
        }

        private int AllocateId()
        {
            if (_freeIds.Count > 0) return _freeIds.Pop();

            int id = _nextId++;
            if (id >= _idToSlot.Length)
            {
                int oldLen = _idToSlot.Length;
                int newLen = oldLen * 2;
                Array.Resize(ref _idToSlot, newLen);
                Array.Resize(ref _idGenerations, newLen);
                for (int i = oldLen; i < newLen; i++) _idToSlot[i] = -1;
            }
            return id;
        }

        private void EnsureSlotCapacity(int required)
        {
            if (required <= _data.Length) return;
            int newCap = Math.Max(required, _data.Length * 2);

            var nextData = new NativeArray<TData>(newCap, Allocator.Persistent);
            if (_count > 0)
                NativeArray<TData>.Copy(_data, 0, nextData, 0, _count);
            _data.Dispose();
            _data = nextData;

            Array.Resize(ref _slotToId, newCap);
        }
    }

    /// <summary>
    /// Multi-threaded C# Job System update manager for GameObject Transforms (IJobParallelForTransform + TransformAccessArray).
    /// Directly inspired by gilzoide/unity-update-manager's UpdateTransformJobManager:
    /// - Schedules parallel Transform math onto worker threads in Tick() (Update) and completes in LateTick() (LateUpdate).
    /// - Synchronized O(1) swap-back removal across both TransformAccessArray and NativeArray&lt;TData&gt;.
    /// - Respects TickGroup Pause &amp; TimeScale (e.g. Bullet-Time on 2,000 bullets/enemies at 0ms Main Thread cost!).
    /// </summary>
    public sealed class TransformJobUpdateManager<TData, TJob> : ITickable, ILateTickable, ITickGrouped, IPrioritized, IDisposable
        where TData : unmanaged
        where TJob : struct, ITransformDataJob<TData>
    {
        private TransformAccessArray _transforms;
        private NativeArray<TData> _data;
        private int[] _slotToId;
        private int[] _idToSlot;
        private uint[] _idGenerations;
        private readonly Stack<int> _freeIds;

        private int _count;
        private int _nextId;
        private uint _generationCounter = 1;
        private bool _hasPendingJob;
        private JobHandle _pendingHandle;
        private bool _disposed;

        public TickGroup TickGroup { get; set; }
        public int Priority { get; set; }
        public int Count => _count;
        public bool IsDisposed => _disposed;

        public TransformJobUpdateManager(
            int initialCapacity = 128,
            TickGroup tickGroup = TickGroup.Gameplay,
            int priority = 0)
        {
            int cap = Mathf.Max(8, initialCapacity);
            TickGroup = tickGroup;
            Priority = priority;

            _transforms = new TransformAccessArray(cap);
            _data = new NativeArray<TData>(cap, Allocator.Persistent);
            _slotToId = new int[cap];
            _idToSlot = new int[cap];
            _idGenerations = new uint[cap];
            for (int i = 0; i < cap; i++) _idToSlot[i] = -1;
            _freeIds = new Stack<int>(cap);
        }

        public JobEntryHandle Register(Transform transform, in TData initialData)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(TransformJobUpdateManager<TData, TJob>));
            if (transform == null) return JobEntryHandle.Invalid;
            CompleteNow();

            int id = AllocateId();
            EnsureSlotCapacity(_count + 1);

            int slot = _count++;
            _transforms.Add(transform);
            _data[slot] = initialData;
            _slotToId[slot] = id;
            _idToSlot[id] = slot;

            uint gen = ++_generationCounter;
            if (gen == 0) gen = ++_generationCounter;
            _idGenerations[id] = gen;

            return new JobEntryHandle(id, gen);
        }

        public bool Unregister(JobEntryHandle handle)
        {
            if (_disposed || !TryResolveSlot(handle, out int slot)) return false;
            CompleteNow();

            int lastSlot = --_count;
            _transforms.RemoveAtSwapBack(slot);

            if (slot != lastSlot)
            {
                int movedId = _slotToId[lastSlot];
                _data[slot] = _data[lastSlot];
                _slotToId[slot] = movedId;
                _idToSlot[movedId] = slot;
            }

            _idToSlot[handle.Id] = -1;
            _idGenerations[handle.Id] = 0;
            _freeIds.Push(handle.Id);
            return true;
        }

        public bool TryGetData(JobEntryHandle handle, out TData value)
        {
            if (_disposed || !TryResolveSlot(handle, out int slot))
            {
                value = default;
                return false;
            }
            CompleteNow();
            value = _data[slot];
            return true;
        }

        public bool SetData(JobEntryHandle handle, in TData value)
        {
            if (_disposed || !TryResolveSlot(handle, out int slot)) return false;
            CompleteNow();
            _data[slot] = value;
            return true;
        }

        public void Tick(float deltaTime)
        {
            if (_disposed || _count == 0 || deltaTime <= 0f) return;
            CompleteNow();

            var job = default(TJob);
            job.Prepare(_data, deltaTime);
            _pendingHandle = job.Schedule(_transforms);
            _hasPendingJob = true;
        }

        public void LateTick(float deltaTime)
        {
            CompleteNow();
        }

        public void CompleteNow()
        {
            if (!_hasPendingJob) return;
            _pendingHandle.Complete();
            _hasPendingJob = false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            CompleteNow();
            _disposed = true;
            _count = 0;

            if (_transforms.isCreated)
                _transforms.Dispose();
            if (_data.IsCreated)
                _data.Dispose();
        }

        private bool TryResolveSlot(JobEntryHandle handle, out int slot)
        {
            if (handle.IsValid && handle.Id < _idToSlot.Length && _idGenerations[handle.Id] == handle.Generation)
            {
                slot = _idToSlot[handle.Id];
                return slot >= 0 && slot < _count;
            }
            slot = -1;
            return false;
        }

        private int AllocateId()
        {
            if (_freeIds.Count > 0) return _freeIds.Pop();

            int id = _nextId++;
            if (id >= _idToSlot.Length)
            {
                int oldLen = _idToSlot.Length;
                int newLen = oldLen * 2;
                Array.Resize(ref _idToSlot, newLen);
                Array.Resize(ref _idGenerations, newLen);
                for (int i = oldLen; i < newLen; i++) _idToSlot[i] = -1;
            }
            return id;
        }

        private void EnsureSlotCapacity(int required)
        {
            if (required <= _data.Length) return;
            int newCap = Math.Max(required, _data.Length * 2);

            var nextData = new NativeArray<TData>(newCap, Allocator.Persistent);
            if (_count > 0)
                NativeArray<TData>.Copy(_data, 0, nextData, 0, _count);
            _data.Dispose();
            _data = nextData;

            Array.Resize(ref _slotToId, newCap);
        }
    }
}
