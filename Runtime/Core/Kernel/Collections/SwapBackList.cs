using System;
using System.Collections.Generic;

namespace GameCore.Kernel
{
    /// <summary>
    /// Contract for entities tracked inside a <see cref="SwapBackList{T}"/> with O(1) add/remove/contains.
    /// Note: Do NOT reset <see cref="SwapIndex"/> inside IPoolable.OnDespawned() if the pool uses
    /// PoolLimitMode.RecycleOldest; <see cref="SwapBackList{T}"/> manages SwapIndex automatically.
    /// </summary>
    public interface ISwapBackItem
    {
        int SwapIndex { get; set; }
    }

    /// <summary>
    /// Zero-GC dense list with O(1) Add (auto-dedup), O(1) Contains, O(1) Remove, and O(1) RemoveAt via swap-back.
    /// Ideal for tracking thousands of pooled enemies, bullets, gems, VFX, or floating UI numbers.
    /// </summary>
    public sealed class SwapBackList<T> where T : class, ISwapBackItem
    {
        private readonly List<T> _items;

        public SwapBackList(int initialCapacity = 32)
        {
            _items = new List<T>(Math.Max(4, initialCapacity));
        }

        public int Count => _items.Count;

        public T this[int index] => _items[index];

        /// <summary>O(1) membership check using the item's SwapIndex.</summary>
        public bool Contains(T item)
        {
            if (item == null) return false;
            int idx = item.SwapIndex;
            return idx >= 0 && idx < _items.Count && ReferenceEquals(_items[idx], item);
        }

        /// <summary>O(1) deduplicated add. Safe with PoolLimitMode.RecycleOldest (never creates duplicate entries).</summary>
        public bool Add(T item)
        {
            if (item == null || Contains(item)) return false;
            item.SwapIndex = _items.Count;
            _items.Add(item);
            return true;
        }

        /// <summary>O(1) swap-back removal by item reference.</summary>
        public bool Remove(T item)
        {
            if (item == null) return false;
            int idx = item.SwapIndex;
            if (idx >= 0 && idx < _items.Count && ReferenceEquals(_items[idx], item))
            {
                RemoveAt(idx);
                return true;
            }

            // Fallback linear scan only if external code desynced SwapIndex
            int fallback = _items.IndexOf(item);
            if (fallback >= 0)
            {
                RemoveAt(fallback);
                return true;
            }
            return false;
        }

        /// <summary>O(1) swap-back removal by dense index.</summary>
        public void RemoveAt(int index)
        {
            int last = _items.Count - 1;
            if (index < 0 || index > last) return;

            var removed = _items[index];
            if (removed != null) removed.SwapIndex = -1;

            if (index != last)
            {
                var moved = _items[last];
                _items[index] = moved;
                if (moved != null) moved.SwapIndex = index;
            }

            _items.RemoveAt(last);
        }

        public void Clear()
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                if (item != null) item.SwapIndex = -1;
            }
            _items.Clear();
        }
    }
}
