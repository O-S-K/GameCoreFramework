using System;
using System.Collections;
using System.Collections.Generic;

namespace GameCore.Kernel
{
    public interface IReadOnlyReactiveValue<T>
    {
        T Value { get; }
        IDisposable Subscribe(Action<T> listener, bool invokeImmediately = false);
    }

    /// <summary>
    /// Lightweight, zero-reflection reactive value for shared game state (Gold, Energy, HP).
    /// Plugs directly into SubscriptionBag for leak-free MVP + Reactive UI sync.
    /// </summary>
    public sealed class ReactiveValue<T> : IReadOnlyReactiveValue<T>, IDisposable
    {
        private readonly List<Action<T>> _listeners = new(4);
        private readonly List<Action<T>> _snapshot = new(4);
        private T _value;

        public T Value
        {
            get => _value;
            set
            {
                if (EqualityComparer<T>.Default.Equals(_value, value)) return;
                _value = value;
                Notify();
            }
        }

        public ReactiveValue(T initialValue = default) => _value = initialValue;

        public void SetSilent(T value) => _value = value;

        public void ForceNotify() => Notify();

        public IDisposable Subscribe(Action<T> listener, bool invokeImmediately = false)
        {
            if (listener == null) throw new ArgumentNullException(nameof(listener));
            _listeners.Add(listener);
            if (invokeImmediately)
                listener.Invoke(_value);
            return new ReactiveSubscription<Action<T>>(_listeners, listener);
        }

        public void Dispose()
        {
            _listeners.Clear();
            _snapshot.Clear();
        }

        private void Notify()
        {
            if (_listeners.Count == 0) return;
            _snapshot.Clear();
            _snapshot.AddRange(_listeners);
            for (int i = 0; i < _snapshot.Count; i++)
                _snapshot[i].Invoke(_value);
        }

        public static implicit operator T(ReactiveValue<T> reactive) => reactive.Value;
        public override string ToString() => _value != null ? _value.ToString() : "null";
    }

    public enum CollectionChangeOp : byte
    {
        Add = 0,
        Remove = 1,
        Replace = 2,
        Reset = 3
    }

    public readonly struct CollectionChangedEvent<T>
    {
        public readonly CollectionChangeOp Operation;
        public readonly int Index;
        public readonly T Item;

        public CollectionChangedEvent(CollectionChangeOp operation, int index, T item)
        {
            Operation = operation;
            Index = index;
            Item = item;
        }
    }

    /// <summary>
    /// Zero-allocation notification reactive list for inventories, leaderboards, and virtual scroll views.
    /// </summary>
    public sealed class ReactiveList<T> : IReadOnlyList<T>, IDisposable
    {
        private readonly List<T> _items;
        private readonly List<Action<CollectionChangedEvent<T>>> _listeners = new(4);
        private readonly List<Action<CollectionChangedEvent<T>>> _snapshot = new(4);

        public int Count => _items.Count;

        public T this[int index]
        {
            get => _items[index];
            set
            {
                if (EqualityComparer<T>.Default.Equals(_items[index], value)) return;
                _items[index] = value;
                Notify(new CollectionChangedEvent<T>(CollectionChangeOp.Replace, index, value));
            }
        }

        public ReactiveList(int capacity = 16) => _items = new List<T>(capacity);
        public ReactiveList(IEnumerable<T> initial) => _items = new List<T>(initial);

        public IDisposable Subscribe(Action<CollectionChangedEvent<T>> listener)
        {
            if (listener == null) throw new ArgumentNullException(nameof(listener));
            _listeners.Add(listener);
            return new ReactiveSubscription<Action<CollectionChangedEvent<T>>>(_listeners, listener);
        }

        public void Add(T item)
        {
            int idx = _items.Count;
            _items.Add(item);
            Notify(new CollectionChangedEvent<T>(CollectionChangeOp.Add, idx, item));
        }

        /// <summary>
        /// Batch insert with a single Reset notification (avoids N UI redraws).
        /// </summary>
        public void AddRange(IEnumerable<T> range)
        {
            _items.AddRange(range);
            Notify(new CollectionChangedEvent<T>(CollectionChangeOp.Reset, -1, default));
        }

        public void ReplaceAll(IEnumerable<T> range)
        {
            _items.Clear();
            if (range != null) _items.AddRange(range);
            Notify(new CollectionChangedEvent<T>(CollectionChangeOp.Reset, -1, default));
        }

        public bool Remove(T item)
        {
            int idx = _items.IndexOf(item);
            if (idx < 0) return false;
            RemoveAt(idx);
            return true;
        }

        public void RemoveAt(int index)
        {
            var removed = _items[index];
            _items.RemoveAt(index);
            Notify(new CollectionChangedEvent<T>(CollectionChangeOp.Remove, index, removed));
        }

        public void Clear()
        {
            if (_items.Count == 0) return;
            _items.Clear();
            Notify(new CollectionChangedEvent<T>(CollectionChangeOp.Reset, -1, default));
        }

        public List<T>.Enumerator GetEnumerator() => _items.GetEnumerator();
        IEnumerator<T> IEnumerable<T>.GetEnumerator() => _items.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();

        public void Dispose()
        {
            _listeners.Clear();
            _snapshot.Clear();
            _items.Clear();
        }

        private void Notify(in CollectionChangedEvent<T> evt)
        {
            if (_listeners.Count == 0) return;
            _snapshot.Clear();
            _snapshot.AddRange(_listeners);
            for (int i = 0; i < _snapshot.Count; i++)
                _snapshot[i].Invoke(evt);
        }
    }

    public readonly struct DictionaryChangedEvent<TKey, TValue>
    {
        public readonly CollectionChangeOp Operation;
        public readonly TKey Key;
        public readonly TValue Value;

        public DictionaryChangedEvent(CollectionChangeOp operation, TKey key, TValue value)
        {
            Operation = operation;
            Key = key;
            Value = value;
        }
    }

    public sealed class ReactiveDictionary<TKey, TValue> : IReadOnlyDictionary<TKey, TValue>, IDisposable
    {
        private readonly Dictionary<TKey, TValue> _dict;
        private readonly List<Action<DictionaryChangedEvent<TKey, TValue>>> _listeners = new(4);
        private readonly List<Action<DictionaryChangedEvent<TKey, TValue>>> _snapshot = new(4);

        public ReactiveDictionary(int capacity = 16) => _dict = new Dictionary<TKey, TValue>(capacity);

        public TValue this[TKey key]
        {
            get => _dict[key];
            set
            {
                bool existed = _dict.TryGetValue(key, out var oldVal);
                if (existed && EqualityComparer<TValue>.Default.Equals(oldVal, value)) return;
                _dict[key] = value;
                Notify(new DictionaryChangedEvent<TKey, TValue>(
                    existed ? CollectionChangeOp.Replace : CollectionChangeOp.Add, key, value));
            }
        }

        public IEnumerable<TKey> Keys => _dict.Keys;
        public IEnumerable<TValue> Values => _dict.Values;
        public int Count => _dict.Count;
        public bool ContainsKey(TKey key) => _dict.ContainsKey(key);
        public bool TryGetValue(TKey key, out TValue value) => _dict.TryGetValue(key, out value);

        public IDisposable Subscribe(Action<DictionaryChangedEvent<TKey, TValue>> listener)
        {
            if (listener == null) throw new ArgumentNullException(nameof(listener));
            _listeners.Add(listener);
            return new ReactiveSubscription<Action<DictionaryChangedEvent<TKey, TValue>>>(_listeners, listener);
        }

        public bool Remove(TKey key)
        {
            if (!_dict.TryGetValue(key, out var removed)) return false;
            _dict.Remove(key);
            Notify(new DictionaryChangedEvent<TKey, TValue>(CollectionChangeOp.Remove, key, removed));
            return true;
        }

        public void Clear()
        {
            if (_dict.Count == 0) return;
            _dict.Clear();
            Notify(new DictionaryChangedEvent<TKey, TValue>(CollectionChangeOp.Reset, default, default));
        }

        public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => _dict.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _dict.GetEnumerator();

        public void Dispose()
        {
            _listeners.Clear();
            _snapshot.Clear();
            _dict.Clear();
        }

        private void Notify(in DictionaryChangedEvent<TKey, TValue> evt)
        {
            if (_listeners.Count == 0) return;
            _snapshot.Clear();
            _snapshot.AddRange(_listeners);
            for (int i = 0; i < _snapshot.Count; i++)
                _snapshot[i].Invoke(evt);
        }
    }

    internal sealed class ReactiveSubscription<THandler> : IDisposable where THandler : class
    {
        private List<THandler> _list;
        private THandler _handler;

        public ReactiveSubscription(List<THandler> list, THandler handler)
        {
            _list = list;
            _handler = handler;
        }

        public void Dispose()
        {
            if (_list == null) return;
            _list.Remove(_handler);
            _list = null;
            _handler = null;
        }
    }
}
