using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Storage
{
    /// <summary>
    /// Debounced auto-save manager: coalesces rapid data mutations into a single disk write (scoped per Location+SubFolder+Key!)
    /// and guarantees immediate synchronous flush when the app pauses or quits.
    /// </summary>
    public sealed class AutoSaveService : IAutoSaveService, IInitializable, IUnscaledTickable
    {
        private sealed class DirtyEntry
        {
            public string CompositeKey;
            public Func<UniTask<bool>> SaveAsyncAction;
            public Func<bool> SaveSyncAction;
            public float RemainingSeconds;
            public float DefaultDebounceSeconds;
        }

        private const float RetrySeconds = 10f;

        private readonly IStorageService _storage;
        private readonly AppBootstrapper _bootstrapper;
        private readonly Dictionary<string, DirtyEntry> _registeredSources = new(8);
        private readonly Dictionary<string, DirtyEntry> _dirty = new(16);
        private readonly List<DirtyEntry> _dueBuffer = new(8);
        // Async saves that have not finished yet, oldest first. A flush saves them again: the app may be killed before they land.
        private readonly List<DirtyEntry> _inFlight = new(4);

        public AutoSaveService(IStorageService storage, AppBootstrapper bootstrapper = null)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _bootstrapper = bootstrapper;
        }

        public void Initialize()
        {
            if (_bootstrapper != null)
            {
                _bootstrapper.OnPauseChanged += HandlePauseChanged;
                _bootstrapper.OnQuitting += FlushAllImmediate;
            }
        }

        public void RegisterSource<T>(string key, Func<T> dataSnapshotProvider, StorageOptions? options = null, float defaultDebounceSeconds = 1.5f)
        {
            if (string.IsNullOrEmpty(key) || dataSnapshotProvider == null) return;

            var effectiveOpt = options ?? _storage.DefaultOptions;
            string compositeKey = $"{effectiveOpt.Location}|{effectiveOpt.SubFolder}|{effectiveOpt.CustomRootPath}|{key}";

            _registeredSources[key] = new DirtyEntry
            {
                CompositeKey = compositeKey,
                DefaultDebounceSeconds = Math.Max(0.1f, defaultDebounceSeconds),
                RemainingSeconds = Math.Max(0.1f, defaultDebounceSeconds),
                SaveAsyncAction = () => _storage.SaveAsync(key, dataSnapshotProvider(), options),
                SaveSyncAction = () => _storage.Save(key, dataSnapshotProvider(), options)
            };
        }

        public void MarkDirty(string key, float? debounceSeconds = null)
        {
            if (string.IsNullOrEmpty(key) || !_registeredSources.TryGetValue(key, out var entry))
                return;

            entry.RemainingSeconds = Math.Max(0.1f, debounceSeconds ?? entry.DefaultDebounceSeconds);
            _dirty[entry.CompositeKey] = entry;
        }

        public void MarkDirty<T>(string key, Func<T> dataSnapshotProvider, StorageOptions? options = null, float debounceSeconds = 1.5f)
        {
            if (string.IsNullOrEmpty(key) || dataSnapshotProvider == null) return;

            var effectiveOpt = options ?? _storage.DefaultOptions;
            string compositeKey = $"{effectiveOpt.Location}|{effectiveOpt.SubFolder}|{effectiveOpt.CustomRootPath}|{key}";

            _dirty[compositeKey] = new DirtyEntry
            {
                CompositeKey = compositeKey,
                DefaultDebounceSeconds = Math.Max(0.1f, debounceSeconds),
                RemainingSeconds = Math.Max(0.1f, debounceSeconds),
                SaveAsyncAction = () => _storage.SaveAsync(key, dataSnapshotProvider(), options),
                SaveSyncAction = () => _storage.Save(key, dataSnapshotProvider(), options)
            };
        }

        public void UnscaledTick(float unscaledDeltaTime)
        {
            if (_dirty.Count == 0) return;

            _dueBuffer.Clear();
            foreach (var entry in _dirty.Values)
            {
                entry.RemainingSeconds -= unscaledDeltaTime;
                if (entry.RemainingSeconds <= 0f)
                    _dueBuffer.Add(entry);
            }

            for (int i = 0; i < _dueBuffer.Count; i++)
            {
                var entry = _dueBuffer[i];
                _dirty.Remove(entry.CompositeKey);
                SaveInBackgroundAsync(entry).Forget();
            }
            _dueBuffer.Clear();
        }

        public async UniTask FlushAllAsync(CancellationToken ct = default)
        {
            if (_dirty.Count == 0) return;
            var snapshot = new List<DirtyEntry>(_dirty.Values);

            for (int i = 0; i < snapshot.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (_dirty.Remove(snapshot[i].CompositeKey))
                    await SaveInBackgroundAsync(snapshot[i]);
            }
        }

        private async UniTask SaveInBackgroundAsync(DirtyEntry entry)
        {
            bool saved = false;
            _inFlight.Add(entry);
            try
            {
                saved = await entry.SaveAsyncAction();
            }
            finally
            {
                _inFlight.Remove(entry);
                bool newerPending = _dirty.ContainsKey(entry.CompositeKey) || _inFlight.Exists(e => e.CompositeKey == entry.CompositeKey);
                if (!saved && !newerPending)
                {
                    entry.RemainingSeconds = RetrySeconds;
                    _dirty[entry.CompositeKey] = entry;
                }
            }
        }

        public void FlushAllImmediate()
        {
            if (_dirty.Count == 0 && _inFlight.Count == 0) return;

            var latest = new Dictionary<string, DirtyEntry>();
            foreach (var entry in _inFlight) latest[entry.CompositeKey] = entry;
            foreach (var entry in _dirty.Values) latest[entry.CompositeKey] = entry;

            foreach (var entry in latest.Values)
            {
                try
                {
                    if (entry.SaveSyncAction())
                    {
                        _dirty.Remove(entry.CompositeKey);
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex); // one broken provider must not stop the other saves
                }
                entry.RemainingSeconds = RetrySeconds;
                _dirty[entry.CompositeKey] = entry;
            }
        }

        public void Dispose()
        {
            FlushAllImmediate();
            if (_bootstrapper != null)
            {
                _bootstrapper.OnPauseChanged -= HandlePauseChanged;
                _bootstrapper.OnQuitting -= FlushAllImmediate;
            }
        }

        private void HandlePauseChanged(bool isPaused)
        {
            if (isPaused)
                FlushAllImmediate();
        }
    }
}
