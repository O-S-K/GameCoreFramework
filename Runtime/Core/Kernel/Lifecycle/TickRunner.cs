using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Kernel
{
    /// <summary>
    /// Centralized pure-C# update &amp; tick dispatcher separating scaled gameplay channels from unscaled system ticks.
    /// - Zero per-frame heap allocations
    /// - Cached priority &amp; TickGroup per entry (zero hot-loop interface casting)
    /// - Per-group Pause &amp; TimeScale (Bullet-Time, Cutscene isolation)
    /// - Built-in time-interval &amp; frame-throttled subscriptions returning IDisposable for SubscriptionBag
    /// - Safe for registration/removal mid-tick
    /// </summary>
    public sealed class TickRunner : ITickService
    {
        private const int GroupCapacity = 10;

        private struct TickEntry<T>
        {
            public T Target;
            public int Priority;
            public byte GroupIndex;
        }

        private sealed class IntervalTask : IDisposable
        {
            public TickRunner Owner;
            public Action<float> Callback;
            public float IntervalSeconds;
            public int FrameInterval;
            public float Elapsed;
            public int FrameCounter;
            public bool Unscaled;
            public byte GroupIndex;
            public bool Disposed;

            public void Dispose()
            {
                if (Disposed) return;
                Disposed = true;
                Owner?.RemoveIntervalTask(this);
                Owner = null;
                Callback = null;
            }
        }

        private sealed class DelegateTickAdapter : ITickable, IUnscaledTickable, IFixedTickable, ILateTickable, IPrioritized, ITickGrouped, IDisposable
        {
            private TickRunner _owner;
            private Action<float> _callback;
            private readonly int _kind; // 0=Update, 1=Unscaled, 2=Fixed, 3=Late
            public int Priority { get; }
            public TickGroup TickGroup { get; }

            public DelegateTickAdapter(TickRunner owner, Action<float> callback, int kind, TickGroup group, int priority)
            {
                _owner = owner;
                _callback = callback;
                _kind = kind;
                TickGroup = group;
                Priority = priority;
            }

            public void Tick(float dt) { if (_kind == 0) _callback?.Invoke(dt); }
            public void UnscaledTick(float dt) { if (_kind == 1) _callback?.Invoke(dt); }
            public void FixedTick(float dt) { if (_kind == 2) _callback?.Invoke(dt); }
            public void LateTick(float dt) { if (_kind == 3) _callback?.Invoke(dt); }

            public void Dispose()
            {
                var owner = _owner;
                _owner = null;
                _callback = null;
                if (owner == null) return;

                switch (_kind)
                {
                    case 0: if (RemoveFrom(owner._tickables, this)) owner._tickDirty = true; break;
                    case 1: if (RemoveFrom(owner._unscaledTickables, this)) owner._unscaledDirty = true; break;
                    case 2: if (RemoveFrom(owner._fixedTickables, this)) owner._fixedDirty = true; break;
                    case 3: if (RemoveFrom(owner._lateTickables, this)) owner._lateDirty = true; break;
                }
            }
        }

        private readonly List<TickEntry<ITickable>> _tickables = new(64);
        private readonly List<TickEntry<IUnscaledTickable>> _unscaledTickables = new(32);
        private readonly List<TickEntry<IFixedTickable>> _fixedTickables = new(32);
        private readonly List<TickEntry<ILateTickable>> _lateTickables = new(32);
        private readonly List<IntervalTask> _intervalTasks = new(16);

        private readonly List<TickEntry<ITickable>> _tickSnapshot = new(64);
        private readonly List<TickEntry<IUnscaledTickable>> _unscaledSnapshot = new(32);
        private readonly List<TickEntry<IFixedTickable>> _fixedSnapshot = new(32);
        private readonly List<TickEntry<ILateTickable>> _lateSnapshot = new(32);
        private readonly List<IntervalTask> _intervalSnapshot = new(16);

        private bool _tickDirty;
        private bool _unscaledDirty;
        private bool _fixedDirty;
        private bool _lateDirty;
        private bool _intervalDirty;

        private readonly bool[] _groupPaused = new bool[GroupCapacity];
        private readonly float[] _groupTimeScales = new float[GroupCapacity];

        private readonly ILogService _log;

        public bool IsPaused { get; set; }
        public float TimeScale { get; set; } = 1f;

        public int TickableCount => _tickables.Count;
        public int UnscaledTickableCount => _unscaledTickables.Count;
        public int FixedTickableCount => _fixedTickables.Count;
        public int LateTickableCount => _lateTickables.Count;
        public int IntervalTaskCount => _intervalTasks.Count;

        public TickRunner(ILogService log = null)
        {
            _log = log;
            ResetAllGroups();
        }

        public void SetGroupPaused(TickGroup group, bool paused)
        {
            int idx = (int)group;
            if (idx >= 0 && idx < GroupCapacity) _groupPaused[idx] = paused;
        }

        public bool IsGroupPaused(TickGroup group)
        {
            int idx = (int)group;
            return idx >= 0 && idx < GroupCapacity && _groupPaused[idx];
        }

        public void SetGroupTimeScale(TickGroup group, float timeScale)
        {
            int idx = (int)group;
            if (idx >= 0 && idx < GroupCapacity) _groupTimeScales[idx] = Mathf.Max(0f, timeScale);
        }

        public float GetGroupTimeScale(TickGroup group)
        {
            int idx = (int)group;
            return idx >= 0 && idx < GroupCapacity ? _groupTimeScales[idx] : 1f;
        }

        public void ResetAllGroups()
        {
            for (int i = 0; i < GroupCapacity; i++)
            {
                _groupPaused[i] = false;
                _groupTimeScales[i] = 1f;
            }
        }

        public void Register(object candidate)
        {
            if (candidate == null) return;

            int priority = GetPriority(candidate);
            byte groupIdx = GetGroupIndex(candidate);

            if (candidate is ITickable t && !Contains(_tickables, t))
            {
                InsertByPriority(_tickables, new TickEntry<ITickable> { Target = t, Priority = priority, GroupIndex = groupIdx });
                _tickDirty = true;
            }

            if (candidate is IUnscaledTickable u && !Contains(_unscaledTickables, u))
            {
                InsertByPriority(_unscaledTickables, new TickEntry<IUnscaledTickable> { Target = u, Priority = priority, GroupIndex = groupIdx });
                _unscaledDirty = true;
            }

            if (candidate is IFixedTickable f && !Contains(_fixedTickables, f))
            {
                InsertByPriority(_fixedTickables, new TickEntry<IFixedTickable> { Target = f, Priority = priority, GroupIndex = groupIdx });
                _fixedDirty = true;
            }

            if (candidate is ILateTickable l && !Contains(_lateTickables, l))
            {
                InsertByPriority(_lateTickables, new TickEntry<ILateTickable> { Target = l, Priority = priority, GroupIndex = groupIdx });
                _lateDirty = true;
            }
        }

        public void Unregister(object candidate)
        {
            if (candidate == null) return;

            if (candidate is ITickable t && RemoveFrom(_tickables, t)) _tickDirty = true;
            if (candidate is IUnscaledTickable u && RemoveFrom(_unscaledTickables, u)) _unscaledDirty = true;
            if (candidate is IFixedTickable f && RemoveFrom(_fixedTickables, f)) _fixedDirty = true;
            if (candidate is ILateTickable l && RemoveFrom(_lateTickables, l)) _lateDirty = true;
        }

        public IDisposable SubscribeUpdate(Action<float> callback, TickGroup group = TickGroup.Default, int priority = 0)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            var adapter = new DelegateTickAdapter(this, callback, 0, group, priority);
            InsertByPriority(_tickables, new TickEntry<ITickable> { Target = adapter, Priority = priority, GroupIndex = (byte)group });
            _tickDirty = true;
            return adapter;
        }

        public IDisposable SubscribeUnscaledUpdate(Action<float> callback, int priority = 0)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            var adapter = new DelegateTickAdapter(this, callback, 1, TickGroup.Default, priority);
            InsertByPriority(_unscaledTickables, new TickEntry<IUnscaledTickable> { Target = adapter, Priority = priority, GroupIndex = 0 });
            _unscaledDirty = true;
            return adapter;
        }

        public IDisposable SubscribeFixedUpdate(Action<float> callback, TickGroup group = TickGroup.Default, int priority = 0)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            var adapter = new DelegateTickAdapter(this, callback, 2, group, priority);
            InsertByPriority(_fixedTickables, new TickEntry<IFixedTickable> { Target = adapter, Priority = priority, GroupIndex = (byte)group });
            _fixedDirty = true;
            return adapter;
        }

        public IDisposable SubscribeLateUpdate(Action<float> callback, TickGroup group = TickGroup.Default, int priority = 0)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            var adapter = new DelegateTickAdapter(this, callback, 3, group, priority);
            InsertByPriority(_lateTickables, new TickEntry<ILateTickable> { Target = adapter, Priority = priority, GroupIndex = (byte)group });
            _lateDirty = true;
            return adapter;
        }

        public IDisposable Every(float intervalSeconds, Action<float> callback, bool unscaled = false, TickGroup group = TickGroup.Default)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            var task = new IntervalTask
            {
                Owner = this,
                Callback = callback,
                IntervalSeconds = Mathf.Max(0.001f, intervalSeconds),
                FrameInterval = 0,
                Unscaled = unscaled,
                GroupIndex = (byte)group
            };
            _intervalTasks.Add(task);
            _intervalDirty = true;
            return task;
        }

        public IDisposable EveryFrames(int frameInterval, Action<float> callback, bool unscaled = false, TickGroup group = TickGroup.Default)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            var task = new IntervalTask
            {
                Owner = this,
                Callback = callback,
                IntervalSeconds = 0f,
                FrameInterval = Mathf.Max(1, frameInterval),
                Unscaled = unscaled,
                GroupIndex = (byte)group
            };
            _intervalTasks.Add(task);
            _intervalDirty = true;
            return task;
        }

        public void Tick(float deltaTime, float unscaledDeltaTime)
        {
            // 1. Unscaled ticks always run even when gameplay is paused
            if (_unscaledTickables.Count > 0)
            {
                if (_unscaledDirty)
                {
                    _unscaledSnapshot.Clear();
                    _unscaledSnapshot.AddRange(_unscaledTickables);
                    _unscaledDirty = false;
                }

                for (int i = 0; i < _unscaledSnapshot.Count; i++)
                {
                    try { _unscaledSnapshot[i].Target.UnscaledTick(unscaledDeltaTime); }
                    catch (Exception ex) { LogException(ex); }
                }
            }

            // 2. Interval & Frame-throttled tasks
            if (_intervalTasks.Count > 0)
            {
                TickIntervalTasks(deltaTime, unscaledDeltaTime);
            }

            // 3. Scaled gameplay ticks respect global + per-group Pause & TimeScale
            if (IsPaused || TimeScale <= 0f || _tickables.Count == 0) return;

            float baseScaledDt = deltaTime * TimeScale;
            if (_tickDirty)
            {
                _tickSnapshot.Clear();
                _tickSnapshot.AddRange(_tickables);
                _tickDirty = false;
            }

            for (int i = 0; i < _tickSnapshot.Count; i++)
            {
                var entry = _tickSnapshot[i];
                byte g = entry.GroupIndex;
                if (_groupPaused[g]) continue;
                float gScale = _groupTimeScales[g];
                if (gScale <= 0f) continue;

                try { entry.Target.Tick(baseScaledDt * gScale); }
                catch (Exception ex) { LogException(ex); }
            }
        }

        public void FixedTick(float fixedDeltaTime)
        {
            if (IsPaused || TimeScale <= 0f || _fixedTickables.Count == 0) return;

            float baseScaledDt = fixedDeltaTime * TimeScale;
            if (_fixedDirty)
            {
                _fixedSnapshot.Clear();
                _fixedSnapshot.AddRange(_fixedTickables);
                _fixedDirty = false;
            }

            for (int i = 0; i < _fixedSnapshot.Count; i++)
            {
                var entry = _fixedSnapshot[i];
                byte g = entry.GroupIndex;
                if (_groupPaused[g]) continue;
                float gScale = _groupTimeScales[g];
                if (gScale <= 0f) continue;

                try { entry.Target.FixedTick(baseScaledDt * gScale); }
                catch (Exception ex) { LogException(ex); }
            }
        }

        public void LateTick(float deltaTime)
        {
            if (IsPaused || TimeScale <= 0f || _lateTickables.Count == 0) return;

            float baseScaledDt = deltaTime * TimeScale;
            if (_lateDirty)
            {
                _lateSnapshot.Clear();
                _lateSnapshot.AddRange(_lateTickables);
                _lateDirty = false;
            }

            for (int i = 0; i < _lateSnapshot.Count; i++)
            {
                var entry = _lateSnapshot[i];
                byte g = entry.GroupIndex;
                if (_groupPaused[g]) continue;
                float gScale = _groupTimeScales[g];
                if (gScale <= 0f) continue;

                try { entry.Target.LateTick(baseScaledDt * gScale); }
                catch (Exception ex) { LogException(ex); }
            }
        }

        public void Dispose()
        {
            _tickables.Clear();
            _unscaledTickables.Clear();
            _fixedTickables.Clear();
            _lateTickables.Clear();
            _intervalTasks.Clear();
            _tickSnapshot.Clear();
            _unscaledSnapshot.Clear();
            _fixedSnapshot.Clear();
            _lateSnapshot.Clear();
            _intervalSnapshot.Clear();
            _tickDirty = _unscaledDirty = _fixedDirty = _lateDirty = _intervalDirty = false;
        }

        private void TickIntervalTasks(float deltaTime, float unscaledDeltaTime)
        {
            if (_intervalDirty)
            {
                _intervalSnapshot.Clear();
                _intervalSnapshot.AddRange(_intervalTasks);
                _intervalDirty = false;
            }

            for (int i = 0; i < _intervalSnapshot.Count; i++)
            {
                var task = _intervalSnapshot[i];
                if (task.Disposed) continue;

                float dt;
                if (task.Unscaled)
                {
                    dt = unscaledDeltaTime;
                }
                else
                {
                    if (IsPaused || TimeScale <= 0f || _groupPaused[task.GroupIndex]) continue;
                    float gScale = _groupTimeScales[task.GroupIndex];
                    if (gScale <= 0f) continue;
                    dt = deltaTime * TimeScale * gScale;
                }

                task.Elapsed += dt;

                if (task.FrameInterval > 0)
                {
                    task.FrameCounter++;
                    if (task.FrameCounter >= task.FrameInterval)
                    {
                        float accumulated = task.Elapsed;
                        task.FrameCounter = 0;
                        task.Elapsed = 0f;
                        try { task.Callback?.Invoke(accumulated); }
                        catch (Exception ex) { LogException(ex); }
                    }
                }
                else if (task.Elapsed >= task.IntervalSeconds)
                {
                    float accumulated = task.Elapsed;
                    task.Elapsed %= task.IntervalSeconds;
                    // The remainder is reported by the next call, so the reported times add up to the real time.
                    try { task.Callback?.Invoke(accumulated - task.Elapsed); }
                    catch (Exception ex) { LogException(ex); }
                }
            }
        }

        private void RemoveIntervalTask(IntervalTask task)
        {
            if (_intervalTasks.Remove(task))
                _intervalDirty = true;
        }

        private static bool Contains<T>(List<TickEntry<T>> list, T target) where T : class
        {
            for (int i = 0; i < list.Count; i++)
                if (ReferenceEquals(list[i].Target, target)) return true;
            return false;
        }

        private static bool RemoveFrom<T>(List<TickEntry<T>> list, T target) where T : class
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(list[i].Target, target))
                {
                    list.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        private static void InsertByPriority<T>(List<TickEntry<T>> list, TickEntry<T> entry)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (entry.Priority < list[i].Priority)
                {
                    list.Insert(i, entry);
                    return;
                }
            }
            list.Add(entry);
        }

        private static int GetPriority(object obj) => obj is IPrioritized p ? p.Priority : 0;

        private static byte GetGroupIndex(object obj)
        {
            if (obj is ITickGrouped g)
            {
                int idx = (int)g.TickGroup;
                if (idx >= 0 && idx < GroupCapacity) return (byte)idx;
            }
            return 0;
        }

        private void LogException(Exception ex)
        {
            if (_log != null) _log.Error(ex.ToString(), "TickRunner");
            else Debug.LogException(ex);
        }
    }
}
