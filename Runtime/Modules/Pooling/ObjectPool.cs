using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Pooling
{
    /// <summary>
    /// Pure C# generic object pool supporting Expand, RecycleOldest (ring-style), and ReturnNull limit policies.
    /// </summary>
    public sealed class ObjectPool<T> : IDisposable where T : class
    {
        private readonly Stack<T> _inactive;
        private readonly LinkedList<T> _activeOrder = new();
        private readonly Dictionary<T, LinkedListNode<T>> _activeNodes;
        private readonly Func<T> _factory;
        private readonly Action<T> _onDestroy;
        private readonly Action<T> _onForceRecycle;
        private int _maxCapacity;
        private readonly PoolLimitMode _limitMode;

        public int ActiveCount => _activeNodes.Count;
        public int InactiveCount => _inactive.Count;
        public int TotalCount => _activeNodes.Count + _inactive.Count;
        public int MaxCapacity => _maxCapacity;

        /// <summary>
        /// Raises the pool's max capacity ceiling if a runtime caller requests a larger cap than PoolCatalogSO configured.
        /// Never shrinks an existing ceiling and leaves unlimited (0) pools untouched.
        /// </summary>
        public void EnsureMinMaxCapacity(int minCapacity)
        {
            if (_maxCapacity > 0 && minCapacity > _maxCapacity)
                _maxCapacity = minCapacity;
        }

        public ObjectPool(
            Func<T> factory,
            Action<T> onDestroy = null,
            int initialCapacity = 16,
            int maxCapacity = 0,
            PoolLimitMode limitMode = PoolLimitMode.Expand,
            Action<T> onForceRecycle = null)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _onDestroy = onDestroy;
            _onForceRecycle = onForceRecycle;
            _maxCapacity = Math.Max(0, maxCapacity);
            _limitMode = limitMode;
            _inactive = new Stack<T>(initialCapacity);
            _activeNodes = new Dictionary<T, LinkedListNode<T>>(initialCapacity);
        }

        public void Prewarm(int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (_maxCapacity > 0 && TotalCount >= _maxCapacity) break;
                var item = _factory();
                if (item != null) _inactive.Push(item);
            }
        }

        public T Rent()
        {
            T item = null;
            while (_inactive.Count > 0)
            {
                var candidate = _inactive.Pop();
                if (candidate != null && !candidate.Equals(null))
                {
                    item = candidate;
                    break;
                }
            }

            if (item == null)
            {
                if (_maxCapacity > 0 && TotalCount >= _maxCapacity)
                {
                    if (_limitMode == PoolLimitMode.ReturnNull)
                        return null;

                    if (_limitMode == PoolLimitMode.RecycleOldest && _activeOrder.First != null)
                    {
                        var oldest = _activeOrder.First.Value;
                        _activeOrder.RemoveFirst();
                        _activeNodes.Remove(oldest);
                        if (oldest is IPoolable oldPoolable) oldPoolable.OnDespawned();
                        _onForceRecycle?.Invoke(oldest);
                        item = oldest;
                    }
                }

                item ??= _factory();
            }

            if (item == null) return null;

            var node = _activeOrder.AddLast(item);
            _activeNodes[item] = node;

            if (item is IPoolable poolable)
                poolable.OnSpawned();

            return item;
        }

        public void Return(T item)
        {
            if (item == null || item.Equals(null)) return;
            if (!_activeNodes.TryGetValue(item, out var node)) return;

            _activeNodes.Remove(item);
            _activeOrder.Remove(node);

            if (item is IPoolable poolable)
                poolable.OnDespawned();

            if (_maxCapacity > 0 && _inactive.Count >= _maxCapacity)
            {
                _onDestroy?.Invoke(item);
                return;
            }

            _inactive.Push(item);
        }

        public void CopyActiveTo(List<T> target)
        {
            target.Clear();
            var node = _activeOrder.First;
            while (node != null)
            {
                target.Add(node.Value);
                node = node.Next;
            }
        }

        public void Dispose()
        {
            while (_inactive.Count > 0)
            {
                var item = _inactive.Pop();
                if (item != null && !item.Equals(null))
                    _onDestroy?.Invoke(item);
            }

            var node = _activeOrder.First;
            while (node != null)
            {
                var item = node.Value;
                if (item != null && !item.Equals(null))
                    _onDestroy?.Invoke(item);
                node = node.Next;
            }

            _activeOrder.Clear();
            _activeNodes.Clear();
        }
    }
}
