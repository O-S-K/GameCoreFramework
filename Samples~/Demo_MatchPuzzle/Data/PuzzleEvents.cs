using GameCore.Kernel;

namespace GameCore.Demo.MatchPuzzle
{
    public readonly struct PuzzleMatchClearedEvent : IEvent
    {
        public readonly int TileCount;
        public readonly int Combo;

        public PuzzleMatchClearedEvent(int count, int combo)
        {
            TileCount = count;
            Combo = combo;
        }
    }

    public readonly struct PuzzleTileSelectedEvent : IEvent
    {
        public readonly int Row;
        public readonly int Col;

        public PuzzleTileSelectedEvent(int row, int col)
        {
            Row = row;
            Col = col;
        }
    }

    public readonly struct PuzzleSwipeRequestedEvent : IEvent
    {
        public readonly int R1;
        public readonly int C1;
        public readonly int R2;
        public readonly int C2;

        public PuzzleSwipeRequestedEvent(int r1, int c1, int r2, int c2)
        {
            R1 = r1;
            C1 = c1;
            R2 = r2;
            C2 = c2;
        }
    }

    public readonly struct PuzzleHintChangedEvent : IEvent
    {
        public readonly bool Active;
        public readonly int R1;
        public readonly int C1;
        public readonly int R2;
        public readonly int C2;

        public PuzzleHintChangedEvent(bool active, int r1, int c1, int r2, int c2)
        {
            Active = active;
            R1 = r1;
            C1 = c1;
            R2 = r2;
            C2 = c2;
        }
    }
}
