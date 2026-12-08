using System;
using GameCore.Kernel;

namespace GameCore.Demo.MatchPuzzle
{
    public sealed class LevelEntryModel
    {
        public int LevelId;
        public int Stars;
        public bool Unlocked;
        public int ChapterIndex;
        public bool IsCurrent;
        public bool IsMilestone;
        public bool MilestoneClaimed;
        public Action<int> OnSelect;
    }

    public sealed class PuzzleSessionState : IDisposable
    {
        public readonly ReactiveValue<int> CurrentLevel = new(1);
        public readonly ReactiveValue<string> ChapterName = new("Crystal Meadow");
        public readonly ReactiveValue<int> Score = new(0);
        public readonly ReactiveValue<int> TargetScore = new(600);
        public readonly ReactiveValue<int> Star2Score = new(900);
        public readonly ReactiveValue<int> Star3Score = new(1300);
        public readonly ReactiveValue<int> MovesLeft = new(15);
        public readonly ReactiveValue<int> IceRemaining = new(0);
        public readonly ReactiveValue<int> IceTotal = new(0);
        public readonly ReactiveValue<int> Combo = new(0);
        public readonly ReactiveValue<int> Coins = new(150);
        public readonly ReactiveValue<int> HammerCount = new(3);
        public readonly ReactiveValue<int> ShuffleCount = new(3);
        public readonly ReactiveValue<int> ExtraMovesCount = new(2);
        public readonly ReactiveValue<bool> HammerModeActive = new(false);
        public readonly ReactiveValue<string> StatusMessage = new("Swap or drag adjacent gems to match!");
        public readonly ReactiveList<LevelEntryModel> LevelCatalogItems = new(100);

        public PuzzleProgressSaveData SaveData = new();
        public PuzzleLevelConfig ActiveConfig;

        public int SelectedRow = -1;
        public int SelectedCol = -1;
        public bool InputLocked;

        public bool HintActive;
        public int HintR1 = -1;
        public int HintC1 = -1;
        public int HintR2 = -1;
        public int HintC2 = -1;

        public void SyncInventoryFromSave()
        {
            if (SaveData == null) SaveData = new PuzzleProgressSaveData();
            Coins.Value = SaveData.Coins;
            HammerCount.Value = SaveData.HammerCount;
            ShuffleCount.Value = SaveData.ShuffleCount;
            ExtraMovesCount.Value = SaveData.ExtraMovesCount;
        }

        public void ClearHint()
        {
            HintActive = false;
            HintR1 = HintC1 = HintR2 = HintC2 = -1;
        }

        public bool AreObjectivesMet()
        {
            return Score.Value >= TargetScore.Value && IceRemaining.Value <= 0;
        }

        public int ComputeCurrentStars()
        {
            if (Score.Value >= Star3Score.Value) return 3;
            if (Score.Value >= Star2Score.Value) return 2;
            if (Score.Value >= TargetScore.Value) return 1;
            return 0;
        }

        public void Dispose()
        {
            CurrentLevel.Dispose();
            ChapterName.Dispose();
            Score.Dispose();
            TargetScore.Dispose();
            Star2Score.Dispose();
            Star3Score.Dispose();
            MovesLeft.Dispose();
            IceRemaining.Dispose();
            IceTotal.Dispose();
            Combo.Dispose();
            Coins.Dispose();
            HammerCount.Dispose();
            ShuffleCount.Dispose();
            ExtraMovesCount.Dispose();
            HammerModeActive.Dispose();
            StatusMessage.Dispose();
            LevelCatalogItems.Dispose();
        }
    }
}
