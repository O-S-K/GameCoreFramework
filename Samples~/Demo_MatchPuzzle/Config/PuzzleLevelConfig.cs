using System;
using System.Collections.Generic;
using GameCore.Abstractions;

namespace GameCore.Demo.MatchPuzzle
{
    [Serializable]
    public struct IceCellSpec
    {
        public int Row;
        public int Col;
        public int Hp;

        public IceCellSpec(int row, int col, int hp)
        {
            Row = row;
            Col = col;
            Hp = hp;
        }
    }

    [Serializable]
    public sealed class PuzzleLevelConfig : IConfigRecord<int>
    {
        public int Id { get; set; }
        public string ChapterName = "Crystal Meadow";
        public int ChapterIndex = 0;
        public int GridSize = 7;
        public int ColorCount = 5;
        public int TargetScore = 600;
        public int Star2Score = 900;
        public int Star3Score = 1300;
        public int MaxMoves = 16;
        public List<IceCellSpec> IceCells = new();
    }
}
