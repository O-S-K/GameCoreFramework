using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Kernel
{
    /// <summary>
    /// Zero-GC 2D (XZ plane) uniform spatial hash grid backed by flat linked-list arrays.
    /// Supports O(1) clear/insert and local neighborhood queries for thousands of entities (bullets, AoE, separation, targeting).
    /// </summary>
    public sealed class SpatialHashGrid2D
    {
        private readonly float _halfWorld;
        private readonly float _invCellSize;
        private readonly int[] _cellHead;
        private readonly int[] _nextEntry;

        public float HalfWorld => _halfWorld;
        public float CellSize { get; }
        public int GridDim { get; }
        public int MaxEntries => _nextEntry.Length;

        public SpatialHashGrid2D(float halfWorld = 60f, float cellSize = 2.5f, int maxEntries = 2048)
        {
            _halfWorld = Mathf.Max(1f, halfWorld);
            CellSize = Mathf.Max(0.1f, cellSize);
            _invCellSize = 1f / CellSize;
            GridDim = Mathf.Max(1, Mathf.CeilToInt((_halfWorld * 2f) / CellSize));

            int totalCells = GridDim * GridDim;
            _cellHead = new int[totalCells];
            _nextEntry = new int[Math.Max(16, maxEntries)];
            Clear();
        }

        public void Clear()
        {
            for (int i = 0; i < _cellHead.Length; i++)
                _cellHead[i] = -1;
        }

        public void PosToCell(Vector3 pos, out int cx, out int cz)
        {
            PosToCell(pos.x, pos.z, out cx, out cz);
        }

        public void PosToCell(float x, float z, out int cx, out int cz)
        {
            int ix = (int)((x + _halfWorld) * _invCellSize);
            int iz = (int)((z + _halfWorld) * _invCellSize);
            if (ix < 0) ix = 0;
            else if (ix >= GridDim) ix = GridDim - 1;
            if (iz < 0) iz = 0;
            else if (iz >= GridDim) iz = GridDim - 1;
            cx = ix;
            cz = iz;
        }

        public void Insert(int index, Vector3 pos)
        {
            Insert(index, pos.x, pos.z);
        }

        public void Insert(int index, float x, float z)
        {
            if ((uint)index >= (uint)_nextEntry.Length) return;
            PosToCell(x, z, out int cx, out int cz);
            int cell = cz * GridDim + cx;
            _nextEntry[index] = _cellHead[cell];
            _cellHead[cell] = index;
        }

        public int GetCellHead(int cx, int cz)
        {
            if ((uint)cx >= (uint)GridDim || (uint)cz >= (uint)GridDim) return -1;
            return _cellHead[cz * GridDim + cx];
        }

        public int GetNext(int index)
        {
            return (uint)index < (uint)_nextEntry.Length ? _nextEntry[index] : -1;
        }

        /// <summary>
        /// Appends all candidate entry indices whose cells intersect the given XZ radius into <paramref name="results"/> (0 GC).
        /// Callers should still verify exact distance against each entity's position.
        /// </summary>
        public int QueryCellCandidates(Vector3 center, float radius, List<int> results)
        {
            if (results == null) return 0;
            int before = results.Count;
            int span = Mathf.Max(1, Mathf.CeilToInt(radius * _invCellSize));
            PosToCell(center.x, center.z, out int cx, out int cz);

            int minX = Mathf.Max(0, cx - span);
            int maxX = Mathf.Min(GridDim - 1, cx + span);
            int minZ = Mathf.Max(0, cz - span);
            int maxZ = Mathf.Min(GridDim - 1, cz + span);

            for (int z = minZ; z <= maxZ; z++)
            {
                int row = z * GridDim;
                for (int x = minX; x <= maxX; x++)
                {
                    int idx = _cellHead[row + x];
                    while (idx >= 0)
                    {
                        results.Add(idx);
                        idx = _nextEntry[idx];
                    }
                }
            }
            return results.Count - before;
        }
    }
}
