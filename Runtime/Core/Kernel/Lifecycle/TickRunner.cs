using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Kernel
{
    /// <summary>
    /// Centralized pure-C# tick dispatcher separating scaled gameplay ticks from unscaled system ticks.
    /// Zero per-frame heap allocations; safe for registration/removal mid-tick.
    /// </summary>
    public sealed class TickRunner : IDisposable
    {
        private readonly List<ITickable> _tickables = new(64);
        private readonly List<IUnscaledTickable> _unscaledTickables = new(32);
        private readonly List<IFixedTickable> _fixedTickables = new(32);
        private readonly List<ILateTickable> _lateTickables = new(32);

        private readonly List<ITickable> _tickSnapshot = new(64);
        private readonly List<IUnscaledTickable> _unscaledSnapshot = new(32);
        private readonly List<IFixedTickable> _fixedSnapshot = new(32);
        private readonly List<ILateTickable> _lateSnapshot = new(32);

        private readonly ILogService _log;

        public bool IsPaused { get; set; }
        public float TimeScale { get; set; } = 1f;

        public int TickableCount => _tickables.Count;
        public int UnscaledTickableCount => _unscaledTickables.Count;

        public TickRunner(ILogService log = null)
        {
            _log = log;
        }

        public void Register(object candidate)
        {
            if (candidate == null) return;

            if (candidate is ITickable t && !_tickables.Contains(t))
                InsertByPriority(_tickables, t);

            if (candidate is IUnscaledTickable u && !_unscaledTickables.Contains(u))
                InsertByPriority(_unscaledTickables, u);

            if (candidate is IFixedTickable f && !_fixedTickables.Contains(f))
                InsertByPriority(_fixedTickables, f);

            if (candidate is ILateTickable l && !_lateTickables.Contains(l))
                InsertByPriority(_lateTickables, l);
        }

        public void Unregister(object candidate)
        {
            if (candidate == null) return;

            if (candidate is ITickable t) _tickables.Remove(t);
            if (candidate is IUnscaledTickable u) _unscaledTickables.Remove(u);
            if (candidate is IFixedTickable f) _fixedTickables.Remove(f);
            if (candidate is ILateTickable l) _lateTickables.Remove(l);
        }

        public void Tick(float deltaTime, float unscaledDeltaTime)
        {
            // 1. Unscaled ticks always run even when gameplay is paused
            if (_unscaledTickables.Count > 0)
            {
                _unscaledSnapshot.Clear();
                _unscaledSnapshot.AddRange(_unscaledTickables);

                for (int i = 0; i < _unscaledSnapshot.Count; i++)
                {
                    try { _unscaledSnapshot[i].UnscaledTick(unscaledDeltaTime); }
                    catch (Exception ex) { LogException(ex); }
                }
            }

            // 2. Scaled gameplay ticks respect Pause & TimeScale
            if (IsPaused || TimeScale <= 0f || _tickables.Count == 0) return;

            float scaledDt = deltaTime * TimeScale;
            _tickSnapshot.Clear();
            _tickSnapshot.AddRange(_tickables);

            for (int i = 0; i < _tickSnapshot.Count; i++)
            {
                try { _tickSnapshot[i].Tick(scaledDt); }
                catch (Exception ex) { LogException(ex); }
            }
        }

        public void FixedTick(float fixedDeltaTime)
        {
            if (IsPaused || TimeScale <= 0f || _fixedTickables.Count == 0) return;

            float scaledDt = fixedDeltaTime * TimeScale;
            _fixedSnapshot.Clear();
            _fixedSnapshot.AddRange(_fixedTickables);

            for (int i = 0; i < _fixedSnapshot.Count; i++)
            {
                try { _fixedSnapshot[i].FixedTick(scaledDt); }
                catch (Exception ex) { LogException(ex); }
            }
        }

        public void LateTick(float deltaTime)
        {
            if (IsPaused || TimeScale <= 0f || _lateTickables.Count == 0) return;

            float scaledDt = deltaTime * TimeScale;
            _lateSnapshot.Clear();
            _lateSnapshot.AddRange(_lateTickables);

            for (int i = 0; i < _lateSnapshot.Count; i++)
            {
                try { _lateSnapshot[i].LateTick(scaledDt); }
                catch (Exception ex) { LogException(ex); }
            }
        }

        public void Dispose()
        {
            _tickables.Clear();
            _unscaledTickables.Clear();
            _fixedTickables.Clear();
            _lateTickables.Clear();
            _tickSnapshot.Clear();
            _unscaledSnapshot.Clear();
            _fixedSnapshot.Clear();
            _lateSnapshot.Clear();
        }

        private static void InsertByPriority<T>(List<T> list, T item)
        {
            int itemPriority = GetPriority(item);
            for (int i = 0; i < list.Count; i++)
            {
                if (itemPriority < GetPriority(list[i]))
                {
                    list.Insert(i, item);
                    return;
                }
            }
            list.Add(item);
        }

        private static int GetPriority(object obj) => obj is IPrioritized p ? p.Priority : 0;

        private void LogException(Exception ex)
        {
            if (_log != null) _log.Error(ex.ToString(), "TickRunner");
            else Debug.LogException(ex);
        }
    }
}
