using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Demo.MatchPuzzle
{
    public enum SpecialTileType : byte
    {
        None = 0,
        StripedH = 1,
        StripedV = 2,
        Bomb = 3,
        Rainbow = 4
    }

    public enum BoosterType : byte
    {
        Hammer = 0,
        Shuffle = 1,
        ExtraMoves = 2
    }

    public readonly struct GridPos : IEquatable<GridPos>
    {
        public readonly int Row;
        public readonly int Col;

        public GridPos(int row, int col)
        {
            Row = row;
            Col = col;
        }

        public bool Equals(GridPos other) => Row == other.Row && Col == other.Col;
        public override bool Equals(object obj) => obj is GridPos other && Equals(other);
        public override int GetHashCode() => (Row << 8) ^ Col;
        public static bool operator ==(GridPos a, GridPos b) => a.Equals(b);
        public static bool operator !=(GridPos a, GridPos b) => !a.Equals(b);
        public override string ToString() => $"({Row},{Col})";
    }

    public struct TileCell
    {
        public int TileId;
        public int Color;
        public SpecialTileType Special;
        public byte IceHp;

        public bool IsEmpty => Color < 0 && Special != SpecialTileType.Rainbow;
        public bool IsSpecial => Special != SpecialTileType.None;
    }

    public readonly struct SpecialSpawnInfo
    {
        public readonly GridPos Pos;
        public readonly int Color;
        public readonly SpecialTileType Special;

        public SpecialSpawnInfo(GridPos pos, int color, SpecialTileType special)
        {
            Pos = pos;
            Color = color;
            Special = special;
        }
    }

    public readonly struct IceDamageInfo
    {
        public readonly GridPos Pos;
        public readonly byte NewIceHp;

        public IceDamageInfo(GridPos pos, byte newIceHp)
        {
            Pos = pos;
            NewIceHp = newIceHp;
        }
    }

    public readonly struct TriggeredSpecialInfo
    {
        public readonly GridPos Pos;
        public readonly SpecialTileType Special;

        public TriggeredSpecialInfo(GridPos pos, SpecialTileType special)
        {
            Pos = pos;
            Special = special;
        }
    }

    public readonly struct FallMoveInfo
    {
        public readonly int TileId;
        public readonly int FromRow;
        public readonly int FromCol;
        public readonly int ToRow;
        public readonly int ToCol;
        public readonly bool IsNewSpawn;
        public readonly int Color;
        public readonly SpecialTileType Special;

        public FallMoveInfo(
            int tileId,
            int fromRow,
            int fromCol,
            int toRow,
            int toCol,
            bool isNewSpawn,
            int color,
            SpecialTileType special)
        {
            TileId = tileId;
            FromRow = fromRow;
            FromCol = fromCol;
            ToRow = toRow;
            ToCol = toCol;
            IsNewSpawn = isNewSpawn;
            Color = color;
            Special = special;
        }
    }

    public sealed class BoardStepResult
    {
        public readonly List<GridPos> ClearedCells = new(32);
        public readonly List<SpecialSpawnInfo> SpawnedSpecials = new(4);
        public readonly List<IceDamageInfo> DamagedIceCells = new(16);
        public readonly List<TriggeredSpecialInfo> TriggeredSpecials = new(8);
        public readonly List<FallMoveInfo> FallMoves = new(32);

        public int ScoreGained;
        public int IceBrokenCount;
        public int ComboIndex = 1;
        public bool WasSpecialCombo;
        public string ComboLabel = string.Empty;
        public GridPos CenterPos;

        public bool HasClearedAny => ClearedCells.Count > 0 || SpawnedSpecials.Count > 0 || DamagedIceCells.Count > 0;
    }

    /// <summary>
    /// Pure C# Match-3 Board Engine (core state, generation, sync &amp; swap primitives).
    /// </summary>
    public sealed partial class PuzzleBoardEngine
    {
        private readonly System.Random _rng;
        private int _nextTileId = 1;

        public int Size { get; private set; }
        public int ColorCount { get; private set; }
        public int[,] Grid { get; private set; }
        public TileCell[,] Cells { get; private set; }
        public int IceRemaining { get; private set; }

        public PuzzleBoardEngine(int? seed = null)
        {
            _rng = seed.HasValue ? new System.Random(seed.Value) : new System.Random();
        }

        public void GenerateBoard(int size, int colorCount)
        {
            GenerateBoard(size, colorCount, null);
        }

        public void GenerateBoard(int size, int colorCount, IReadOnlyList<IceCellSpec> iceSpecs)
        {
            Size = Mathf.Clamp(size, 5, 8);
            ColorCount = Mathf.Clamp(colorCount, 3, 6);
            Grid = new int[Size, Size];
            Cells = new TileCell[Size, Size];

            for (int r = 0; r < Size; r++)
            {
                for (int c = 0; c < Size; c++)
                {
                    int color;
                    do
                    {
                        color = _rng.Next(0, ColorCount);
                    } while (CausesInitialMatch(r, c, color));

                    Cells[r, c] = new TileCell
                    {
                        TileId = _nextTileId++,
                        Color = color,
                        Special = SpecialTileType.None,
                        IceHp = 0
                    };
                    Grid[r, c] = color;
                }
            }

            if (iceSpecs != null)
            {
                for (int i = 0; i < iceSpecs.Count; i++)
                {
                    var spec = iceSpecs[i];
                    if (IsInBounds(spec.Row, spec.Col))
                        Cells[spec.Row, spec.Col].IceHp = (byte)Mathf.Clamp(spec.Hp, 0, 2);
                }
            }

            RecountIce();
            SyncCellsToGrid();

            // Guarantee at least one valid move on initial board
            if (!FindBestValidMove(out _, out _, out _, out _))
                AutoShuffle();
        }

        public bool IsInBounds(int r, int c) => r >= 0 && r < Size && c >= 0 && c < Size;

        public bool AreAdjacent(int r1, int c1, int r2, int c2)
        {
            return IsInBounds(r1, c1) && IsInBounds(r2, c2) && Math.Abs(r1 - r2) + Math.Abs(c1 - c2) == 1;
        }

        /// <summary>
        /// Syncs external edits made directly to Grid[r, c] (e.g. unit/PlayMode tests) into Cells[r, c].
        /// </summary>
        public void SyncGridToCells()
        {
            if (Grid == null || Cells == null) return;
            for (int r = 0; r < Size; r++)
            {
                for (int c = 0; c < Size; c++)
                {
                    int gColor = Grid[r, c];
                    if (Cells[r, c].Color != gColor)
                    {
                        Cells[r, c].Color = gColor;
                        if (gColor >= 0 && Cells[r, c].Special == SpecialTileType.Rainbow)
                            Cells[r, c].Special = SpecialTileType.None;
                        else if (gColor < 0 && Cells[r, c].Special != SpecialTileType.Rainbow)
                            Cells[r, c].Special = SpecialTileType.None;
                    }
                }
            }
        }

        /// <summary>
        /// Mirrors Cells[r, c].Color back into Grid[r, c].
        /// </summary>
        public void SyncCellsToGrid()
        {
            if (Grid == null || Cells == null) return;
            for (int r = 0; r < Size; r++)
            {
                for (int c = 0; c < Size; c++)
                    Grid[r, c] = Cells[r, c].Color;
            }
        }

        public void Swap(int r1, int c1, int r2, int c2)
        {
            SyncGridToCells();
            if (!IsInBounds(r1, c1) || !IsInBounds(r2, c2)) return;

            var a = Cells[r1, c1];
            var b = Cells[r2, c2];

            // IceHp remains anchored to the board slot; only gems/specials swap
            byte iceA = a.IceHp;
            byte iceB = b.IceHp;
            a.IceHp = iceB;
            b.IceHp = iceA;

            Cells[r1, c1] = b;
            Cells[r2, c2] = a;
            SyncCellsToGrid();
        }

        public bool IsSpecialSwap(int r1, int c1, int r2, int c2)
        {
            SyncGridToCells();
            if (!IsInBounds(r1, c1) || !IsInBounds(r2, c2)) return false;

            var a = Cells[r1, c1];
            var b = Cells[r2, c2];
            if (a.IsEmpty || b.IsEmpty) return false;

            if (a.Special == SpecialTileType.Rainbow || b.Special == SpecialTileType.Rainbow)
                return true;

            return a.IsSpecial && b.IsSpecial;
        }

        private void RecountIce()
        {
            int count = 0;
            for (int r = 0; r < Size; r++)
                for (int c = 0; c < Size; c++)
                    if (Cells[r, c].IceHp > 0) count++;
            IceRemaining = count;
        }

        private bool CausesInitialMatch(int r, int c, int color)
        {
            if (c >= 2 && Cells[r, c - 1].Color == color && Cells[r, c - 2].Color == color) return true;
            if (r >= 2 && Cells[r - 1, c].Color == color && Cells[r - 2, c].Color == color) return true;
            return false;
        }
    }
}
