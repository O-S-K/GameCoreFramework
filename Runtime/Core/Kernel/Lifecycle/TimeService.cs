using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Kernel
{
    /// <summary>
    /// Centralized time abstraction separating Gameplay Time, Unscaled Time, and UTC/Server Time.
    /// Supports pausable timers and deterministic time mocking for QA/Unit Tests.
    /// </summary>
    public interface ITimeService
    {
        bool IsPaused { get; }
        float TimeScale { get; }
        float DeltaTime { get; }
        float UnscaledDeltaTime { get; }
        double GameplayElapsed { get; }
        DateTime UtcNow { get; }

        void SetPaused(bool paused);
        void SetTimeScale(float scale, bool syncUnityTimeScale = false);
        void SyncServerTime(DateTime serverUtcNow);

        IDisposable ScheduleAfter(float delaySeconds, Action callback, bool useUnscaledTime = false);
        IDisposable ScheduleInterval(float intervalSeconds, Action callback, bool useUnscaledTime = false);
    }

    public sealed class TimeService : ITimeService, ITickable, IUnscaledTickable, IPrioritized, IDisposable
    {
        private sealed class TimerEntry : IDisposable
        {
            public float Remaining;
            public float Interval;
            public bool Repeating;
            public bool Unscaled;
            public Action Callback;
            public bool Cancelled;

            public void Dispose()
            {
                Cancelled = true;
                Callback = null;
            }
        }

        private readonly TickRunner _tickRunner;
        private readonly List<TimerEntry> _timers = new(32);
        private TimeSpan _serverOffset = TimeSpan.Zero;

        public int Priority => -1000;
        public bool IsPaused => _tickRunner.IsPaused;
        public float TimeScale => _tickRunner.TimeScale;
        public float DeltaTime { get; private set; }
        public float UnscaledDeltaTime { get; private set; }
        public double GameplayElapsed { get; private set; }
        public DateTime UtcNow => DateTime.UtcNow + _serverOffset;

        public TimeService(TickRunner tickRunner)
        {
            _tickRunner = tickRunner ?? throw new ArgumentNullException(nameof(tickRunner));
        }

        public void SetPaused(bool paused) => _tickRunner.IsPaused = paused;

        public void SetTimeScale(float scale, bool syncUnityTimeScale = false)
        {
            float clamped = Mathf.Max(0f, scale);
            _tickRunner.TimeScale = clamped;
            if (syncUnityTimeScale)
                Time.timeScale = clamped;
        }

        public void SyncServerTime(DateTime serverUtcNow)
        {
            _serverOffset = serverUtcNow.ToUniversalTime() - DateTime.UtcNow;
        }

        public IDisposable ScheduleAfter(float delaySeconds, Action callback, bool useUnscaledTime = false)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            var entry = new TimerEntry
            {
                Remaining = Mathf.Max(0f, delaySeconds),
                Interval = 0f,
                Repeating = false,
                Unscaled = useUnscaledTime,
                Callback = callback
            };
            _timers.Add(entry);
            return entry;
        }

        public IDisposable ScheduleInterval(float intervalSeconds, Action callback, bool useUnscaledTime = false)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            float interval = Mathf.Max(0.001f, intervalSeconds);
            var entry = new TimerEntry
            {
                Remaining = interval,
                Interval = interval,
                Repeating = true,
                Unscaled = useUnscaledTime,
                Callback = callback
            };
            _timers.Add(entry);
            return entry;
        }

        public void Tick(float deltaTime)
        {
            DeltaTime = deltaTime;
            GameplayElapsed += deltaTime;
            AdvanceTimers(deltaTime, unscaled: false);
        }

        public void UnscaledTick(float unscaledDeltaTime)
        {
            UnscaledDeltaTime = unscaledDeltaTime;
            AdvanceTimers(unscaledDeltaTime, unscaled: true);
        }

        public void Dispose() => _timers.Clear();

        private void AdvanceTimers(float dt, bool unscaled)
        {
            for (int i = _timers.Count - 1; i >= 0; i--)
            {
                var timer = _timers[i];
                if (timer.Cancelled)
                {
                    _timers.RemoveAt(i);
                    continue;
                }

                if (timer.Unscaled != unscaled) continue;

                timer.Remaining -= dt;
                if (timer.Remaining <= 0f)
                {
                    var cb = timer.Callback;
                    if (timer.Repeating)
                    {
                        timer.Remaining += timer.Interval;
                    }
                    else
                    {
                        timer.Cancelled = true;
                        _timers.RemoveAt(i);
                    }

                    cb?.Invoke();
                }
            }
        }
    }
}
