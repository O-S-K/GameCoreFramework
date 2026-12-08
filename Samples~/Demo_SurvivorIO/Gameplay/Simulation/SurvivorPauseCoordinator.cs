using System;
using System.Collections.Generic;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    /// <summary>
    /// Ref-counted pause coordinator ensuring overlapping pause reasons (e.g. multi-level-up popups + pause menu)
    /// only unpause simulation once every active lock has been released.
    /// </summary>
    public sealed class SurvivorPauseCoordinator
    {
        private readonly ITimeService _time;
        private readonly Dictionary<string, int> _locks = new(8);
        private int _totalLockCount;

        public int TotalLockCount => _totalLockCount;
        public bool HasLock(string reason) => _locks.TryGetValue(reason, out int c) && c > 0;

        public SurvivorPauseCoordinator(ITimeService time)
        {
            _time = time ?? throw new ArgumentNullException(nameof(time));
        }

        public void Acquire(string reason)
        {
            if (string.IsNullOrEmpty(reason)) reason = "default";
            _locks.TryGetValue(reason, out int count);
            _locks[reason] = count + 1;
            _totalLockCount++;
            _time.SetPaused(true);
        }

        public void Release(string reason)
        {
            if (string.IsNullOrEmpty(reason)) reason = "default";
            if (!_locks.TryGetValue(reason, out int count) || count <= 0) return;

            count--;
            if (count == 0) _locks.Remove(reason);
            else _locks[reason] = count;

            _totalLockCount = Mathf.Max(0, _totalLockCount - 1);
            if (_totalLockCount == 0)
                _time.SetPaused(false);
        }

        public void ReleaseAllForReason(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return;
            if (!_locks.TryGetValue(reason, out int count) || count <= 0) return;
            _locks.Remove(reason);
            _totalLockCount = Mathf.Max(0, _totalLockCount - count);
            if (_totalLockCount == 0)
                _time.SetPaused(false);
        }

        public void ClearAll()
        {
            _locks.Clear();
            _totalLockCount = 0;
            _time.SetPaused(false);
        }
    }
}
