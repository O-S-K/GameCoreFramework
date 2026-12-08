using System;
using System.Collections.Generic;
using GameCore.Abstractions;
using GameCore.Storage;

namespace GameCore.Demo.MatchPuzzle
{
    [Serializable]
    public sealed class PuzzleProgressSaveData : IVersionedData
    {
        public int SchemaVersion { get; set; } = 2;
        public int HighestUnlockedLevel = 1;
        public Dictionary<int, int> StarsByLevel = new();
        public int Coins = 150;
        public int HammerCount = 3;
        public int ShuffleCount = 3;
        public int ExtraMovesCount = 2;
        public List<int> ClaimedMilestones = new();
    }

    public sealed class PuzzleSaveV1ToV2Migrator : ISaveMigrator
    {
        public bool CanMigrate(Type dataType, int fromVersion)
        {
            return dataType == typeof(PuzzleProgressSaveData) && fromVersion < 2;
        }

        public object Migrate(Type dataType, object data, int fromVersion)
        {
            if (data is not PuzzleProgressSaveData save) return data;

            if (save.StarsByLevel == null) save.StarsByLevel = new Dictionary<int, int>();
            if (save.ClaimedMilestones == null) save.ClaimedMilestones = new List<int>();
            if (save.HighestUnlockedLevel < 1) save.HighestUnlockedLevel = 1;

            // V1 saves lacked Coins & Booster inventory: seed generous starter kit
            if (save.Coins <= 0) save.Coins = 150;
            if (save.HammerCount <= 0) save.HammerCount = 3;
            if (save.ShuffleCount <= 0) save.ShuffleCount = 3;
            if (save.ExtraMovesCount <= 0) save.ExtraMovesCount = 2;

            save.SchemaVersion = 2;
            return save;
        }
    }
}
