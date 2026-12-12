using System;
using System.Collections.Generic;
using GameCore.Abstractions;
using GameCore.Data;
using UnityEngine;

namespace GameCore.Demo.MatchPuzzle
{
    [Serializable]
    public sealed class PuzzleLevelBalanceRow : IDataRow<int>, IDataRowValidatable
    {
        [DataColumn("Id", Required = true)] public int LevelId;
        [DataColumn("Variant", Required = false)] public string VariantName;
        [DataColumn("ChapterName", Required = true)] public string ChapterName;
        [DataColumn("GridSize", Required = true)] public int GridSize;
        [DataColumn("ColorCount", Required = true)] public int ColorCount;
        [DataColumn("TargetScore", Required = true)] public int TargetScore;
        [DataColumn("MaxMoves", Required = true)] public int MaxMoves;

        public int Id => LevelId;
        public string Variant => VariantName;

        public void ValidateRow(List<string> errors)
        {
            if (LevelId <= 0)
                errors.Add($"LevelId must be > 0 (was {LevelId}).");
            if (GridSize < 5 || GridSize > 8)
                errors.Add($"Level {LevelId}: GridSize must be 5..8 (was {GridSize}).");
            if (ColorCount < 3 || ColorCount > 6)
                errors.Add($"Level {LevelId}: ColorCount must be 3..6 (was {ColorCount}).");
            if (TargetScore <= 0)
                errors.Add($"Level {LevelId}: TargetScore must be > 0 (was {TargetScore}).");
            if (MaxMoves < 5)
                errors.Add($"Level {LevelId}: MaxMoves must be >= 5 (was {MaxMoves}).");
        }
    }

    /// <summary>
    /// Real production example of a baked CSV / Google Sheets ScriptableObject data table
    /// supporting O(1) runtime lookup and live A/B variant overrides ("hard_mode").
    /// Bake via GameCore -> Dashboard (Hub) -> Data Tables &amp; Baker.
    /// </summary>
    [CreateAssetMenu(fileName = "PuzzleLevelBalanceTableSO", menuName = "GameCore/Demo/Puzzle Level Balance Table")]
    public sealed class PuzzleLevelBalanceTableSO : DataTableSO<int, PuzzleLevelBalanceRow>
    {
    }
}
