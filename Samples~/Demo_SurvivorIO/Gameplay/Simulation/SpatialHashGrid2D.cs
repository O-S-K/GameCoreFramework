using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    /// <summary>
    /// Zero-GC 2D spatial hash grid covering the 120m x 120m Survivor arena.
    /// </summary>
    internal sealed class SpatialHashGrid2D
    {
        private const float HalfWorld = 60f;
        private const float CellSize = 2.5f;
        private const int GridDim = 48; // 48 * 2.5 = 120m
        private const int TotalCells = GridDim * GridDim;
        private const int MaxEntries = 256;

        private readonly int[] _cellHead = new int[TotalCells];
        private readonly int[] _nextEntry = new int[MaxEntries];

        public void Clear()
        {
            for (int i = 0; i < _cellHead.Length; i++)
                _cellHead[i] = -1;
        }

        public static void PosToCell(Vector3 pos, out int cx, out int cz)
        {
            cx = Mathf.Clamp((int)((pos.x + HalfWorld) / CellSize), 0, GridDim - 1);
            cz = Mathf.Clamp((int)((pos.z + HalfWorld) / CellSize), 0, GridDim - 1);
        }

        public void Insert(int index, Vector3 pos)
        {
            if (index < 0 || index >= MaxEntries) return;
            PosToCell(pos, out int cx, out int cz);
            int cell = cz * GridDim + cx;
            _nextEntry[index] = _cellHead[cell];
            _cellHead[cell] = index;
        }

        public int GetCellHead(int cx, int cz)
        {
            if (cx < 0 || cx >= GridDim || cz < 0 || cz >= GridDim) return -1;
            return _cellHead[cz * GridDim + cx];
        }

        public int GetNext(int index) => (index >= 0 && index < MaxEntries) ? _nextEntry[index] : -1;
        public static int Dim => GridDim;
        public static float CellWidth => CellSize;
    }
}
