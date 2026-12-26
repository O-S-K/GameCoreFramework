using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace GameCore.Kernel
{
    /// <summary>
    /// Marker interface for value-type events (struct) to guarantee zero heap allocation on Publish.
    /// </summary>
    public interface IEvent { }

    public interface IEventBus : IDisposable
    {
        IDisposable Subscribe<T>(Action<T> handler, bool replayLast = false) where T : struct, IEvent;
        IDisposable SubscribeAsync<T>(Func<T, CancellationToken, UniTask> handler, bool replayLast = false) where T : struct, IEvent;
        void Publish<T>(in T evt, bool sticky = false) where T : struct, IEvent;
        UniTask PublishAsync<T>(T evt, bool sticky = false, CancellationToken ct = default) where T : struct, IEvent;
        bool TryGetLast<T>(out T lastEvent) where T : struct, IEvent;
        void ClearLast<T>() where T : struct, IEvent;
        void ClearAllLast();
    }

    /// <summary>
    /// Aggregates multiple IDisposable subscriptions so a presenter/controller can unsubscribe everything in one call.
    /// </summary>
    public sealed class SubscriptionBag : IDisposable
    {
        private readonly List<IDisposable> _items = new(8);

        public int Count => _items.Count;

        public void Add(IDisposable subscription)
        {
            if (subscription != null)
                _items.Add(subscription);
        }

        public void Clear()
        {
            for (int i = _items.Count - 1; i >= 0; i--)
                _items[i]?.Dispose();
            _items.Clear();
        }

        public void Dispose() => Clear();
    }

    /// <summary>
    /// Typed, struct-based EventBus with reusable snapshot buffers (zero allocation on Publish) and optional sticky replay.
    /// </summary>
    /// <summary>One event type as seen by <see cref="EventBus.GetDebugSnapshot"/>.</summary>
    public readonly struct EventChannelDebugInfo
    {
        public readonly Type EventType;
        /// <summary>Sync handlers first (<see cref="SyncCount"/> of them), then async handlers.</summary>
        public readonly Delegate[] Handlers;
        public readonly int SyncCount;
        public readonly bool HasLast;
        /// <summary>Boxed last sticky event, or null.</summary>
        public readonly object LastEvent;

        public int AsyncCount => Handlers.Length - SyncCount;

        public EventChannelDebugInfo(Type eventType, Delegate[] handlers, int syncCount, bool hasLast, object lastEvent)
        {
            EventType = eventType;
            Handlers = handlers;
            SyncCount = syncCount;
            HasLast = hasLast;
            LastEvent = lastEvent;
        }
    }

    public sealed class EventBus : IEventBus
    {
        private interface IChannel
        {
            void ClearLast();
            void Clear();
            void MarkSyncDirty();
            void MarkAsyncDirty();
            EventChannelDebugInfo GetDebugInfo();
        }

        private sealed class Channel<T> : IChannel where T : struct, IEvent
        {
            private readonly List<Action<T>> _syncHandlers = new(8);
            private Action<T>[] _syncSnapshot = Array.Empty<Action<T>>();

            private readonly List<Func<T, CancellationToken, UniTask>> _asyncHandlers = new(4);
            private Func<T, CancellationToken, UniTask>[] _asyncSnapshot = Array.Empty<Func<T, CancellationToken, UniTask>>();

            private readonly ILogService _log;
            private bool _hasLast;
            private T _lastEvent;
            private bool _syncDirty;
            private bool _asyncDirty;

            public Channel(ILogService log) => _log = log;
            public void MarkSyncDirty() => _syncDirty = true;
            public void MarkAsyncDirty() => _asyncDirty = true;

            public IDisposable AddSync(Action<T> handler, bool replayLast)
            {
                _syncHandlers.Add(handler);
                _syncDirty = true;
                if (replayLast && _hasLast)
                {
                    try { handler.Invoke(_lastEvent); }
                    catch (Exception ex) { LogError(ex); }
                }
                return new Subscription<Action<T>>(_syncHandlers, handler, this, isAsync: false);
            }

            public IDisposable AddAsync(Func<T, CancellationToken, UniTask> handler, bool replayLast)
            {
                _asyncHandlers.Add(handler);
                _asyncDirty = true;
                if (replayLast && _hasLast)
                    InvokeAsyncSafe(handler, _lastEvent, CancellationToken.None).Forget();
                return new Subscription<Func<T, CancellationToken, UniTask>>(_asyncHandlers, handler, this, isAsync: true);
            }

            public bool TryGetLast(out T last)
            {
                last = _lastEvent;
                return _hasLast;
            }

            public void ClearLast()
            {
                _hasLast = false;
                _lastEvent = default;
            }

            public EventChannelDebugInfo GetDebugInfo()
            {
                var handlers = new Delegate[_syncHandlers.Count + _asyncHandlers.Count];
                for (int i = 0; i < _syncHandlers.Count; i++) handlers[i] = _syncHandlers[i];
                for (int i = 0; i < _asyncHandlers.Count; i++) handlers[_syncHandlers.Count + i] = _asyncHandlers[i];
                return new EventChannelDebugInfo(typeof(T), handlers, _syncHandlers.Count, _hasLast, _hasLast ? (object)_lastEvent : null);
            }

            // A changed handler list gets a new array; the old one is never touched, because an outer publish may still be going through it.
            private Action<T>[] GetSyncSnapshot()
            {
                if (_syncDirty)
                {
                    _syncSnapshot = _syncHandlers.ToArray();
                    _syncDirty = false;
                }
                return _syncSnapshot;
            }

            private Func<T, CancellationToken, UniTask>[] GetAsyncSnapshot()
            {
                if (_asyncDirty)
                {
                    _asyncSnapshot = _asyncHandlers.ToArray();
                    _asyncDirty = false;
                }
                return _asyncSnapshot;
            }

            public void PublishSync(in T evt, bool sticky)
            {
                if (sticky)
                {
                    _hasLast = true;
                    _lastEvent = evt;
                }

                if (_syncHandlers.Count > 0)
                {
                    var handlers = GetSyncSnapshot();
                    for (int i = 0; i < handlers.Length; i++)
                    {
                        try { handlers[i].Invoke(evt); }
                        catch (Exception ex) { LogError(ex); }
                    }
                }

                if (_asyncHandlers.Count > 0)
                {
                    var handlers = GetAsyncSnapshot();
                    for (int i = 0; i < handlers.Length; i++)
                        InvokeAsyncSafe(handlers[i], evt, CancellationToken.None).Forget();
                }
            }

            public async UniTask PublishAsync(T evt, bool sticky, CancellationToken ct)
            {
                if (sticky)
                {
                    _hasLast = true;
                    _lastEvent = evt;
                }

                if (_syncHandlers.Count > 0)
                {
                    var handlers = GetSyncSnapshot();
                    for (int i = 0; i < handlers.Length; i++)
                    {
                        try { handlers[i].Invoke(evt); }
                        catch (Exception ex) { LogError(ex); }
                    }
                }

                if (_asyncHandlers.Count > 0)
                {
                    var handlers = GetAsyncSnapshot();
                    for (int i = 0; i < handlers.Length; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        await InvokeAsyncSafe(handlers[i], evt, ct);
                    }
                }
            }

            public void Clear()
            {
                _syncHandlers.Clear();
                _syncSnapshot = Array.Empty<Action<T>>();
                _asyncHandlers.Clear();
                _asyncSnapshot = Array.Empty<Func<T, CancellationToken, UniTask>>();
                _syncDirty = false;
                _asyncDirty = false;
                ClearLast();
            }

            private async UniTask InvokeAsyncSafe(Func<T, CancellationToken, UniTask> handler, T evt, CancellationToken ct)
            {
                try
                {
                    await handler.Invoke(evt, ct);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LogError(ex);
                }
            }

            private void LogError(Exception ex)
            {
                if (_log != null) _log.Error(ex.ToString(), $"EventBus<{typeof(T).Name}>");
                else Debug.LogException(ex);
            }
        }

        private sealed class Subscription<THandler> : IDisposable where THandler : class
        {
            private List<THandler> _list;
            private THandler _handler;
            private IChannel _channel;
            private readonly bool _isAsync;

            public Subscription(List<THandler> list, THandler handler, IChannel channel, bool isAsync)
            {
                _list = list;
                _handler = handler;
                _channel = channel;
                _isAsync = isAsync;
            }

            public void Dispose()
            {
                if (_list == null) return;
                if (_list.Remove(_handler) && _channel != null)
                {
                    if (_isAsync) _channel.MarkAsyncDirty();
                    else _channel.MarkSyncDirty();
                }
                _list = null;
                _handler = null;
                _channel = null;
            }
        }

        /// <summary>Optional zero-overhead global hook for external debug tools (e.g. com.gamecore.debug EventBus Monitor).</summary>
        public static Action<Type> OnGlobalEventPublished;

        private readonly Dictionary<Type, IChannel> _channels = new(32);
        private readonly ILogService _log;

        public EventBus(ILogService log = null) => _log = log;

        public IDisposable Subscribe<T>(Action<T> handler, bool replayLast = false) where T : struct, IEvent
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            return GetOrCreateChannel<T>().AddSync(handler, replayLast);
        }

        public IDisposable SubscribeAsync<T>(Func<T, CancellationToken, UniTask> handler, bool replayLast = false) where T : struct, IEvent
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            return GetOrCreateChannel<T>().AddAsync(handler, replayLast);
        }

        public void Publish<T>(in T evt, bool sticky = false) where T : struct, IEvent
        {
            OnGlobalEventPublished?.Invoke(typeof(T));
            if (sticky)
            {
                GetOrCreateChannel<T>().PublishSync(in evt, true);
                return;
            }

            if (_channels.TryGetValue(typeof(T), out var raw))
                ((Channel<T>)raw).PublishSync(in evt, false);
        }

        public UniTask PublishAsync<T>(T evt, bool sticky = false, CancellationToken ct = default) where T : struct, IEvent
        {
            OnGlobalEventPublished?.Invoke(typeof(T));
            if (sticky)
                return GetOrCreateChannel<T>().PublishAsync(evt, true, ct);

            if (_channels.TryGetValue(typeof(T), out var raw))
                return ((Channel<T>)raw).PublishAsync(evt, false, ct);

            return UniTask.CompletedTask;
        }

        public bool TryGetLast<T>(out T lastEvent) where T : struct, IEvent
        {
            if (_channels.TryGetValue(typeof(T), out var raw))
                return ((Channel<T>)raw).TryGetLast(out lastEvent);

            lastEvent = default;
            return false;
        }

        public void ClearLast<T>() where T : struct, IEvent
        {
            if (_channels.TryGetValue(typeof(T), out var raw))
                raw.ClearLast();
        }

        public void ClearAllLast()
        {
            foreach (var ch in _channels.Values)
                ch.ClearLast();
        }

        /// <summary>
        /// Debug snapshot of every event type that has (or had) a subscriber or a sticky value: who listens and the last sticky event.
        /// Allocates; meant for editor tooling and diagnostics, not gameplay code.
        /// </summary>
        public void GetDebugSnapshot(List<EventChannelDebugInfo> results)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            results.Clear();
            foreach (var ch in _channels.Values)
                results.Add(ch.GetDebugInfo());
        }

        public void Dispose()
        {
            foreach (var channel in _channels.Values)
                channel.Clear();
            _channels.Clear();
        }

        private Channel<T> GetOrCreateChannel<T>() where T : struct, IEvent
        {
            var type = typeof(T);
            if (!_channels.TryGetValue(type, out var raw))
            {
                var created = new Channel<T>(_log);
                _channels[type] = created;
                return created;
            }
            return (Channel<T>)raw;
        }
    }
}
