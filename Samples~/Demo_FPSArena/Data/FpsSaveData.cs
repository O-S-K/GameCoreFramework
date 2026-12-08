using System;
using GameCore.Abstractions;

namespace GameCore.Demo.FPSArena
{
    [Serializable]
    public sealed class FpsCareerSaveData : IVersionedData
    {
        public int SchemaVersion { get; set; } = 1;
        public int TotalKills;
        public int TotalHeadshots;
        public int TotalDeaths;
        public int RoundsWon;
        public int CreditsEarned;
        public int AccuracyHits;
        public int AccuracyShots;

        public float GetAccuracyPercent()
        {
            if (AccuracyShots <= 0) return 0f;
            return (float)AccuracyHits / AccuracyShots * 100f;
        }

        public float GetHeadshotPercent()
        {
            if (TotalKills <= 0) return 0f;
            return (float)TotalHeadshots / TotalKills * 100f;
        }
    }

    [Serializable]
    public sealed class FpsSettingsData : IVersionedData
    {
        public int SchemaVersion { get; set; } = 1;
        public float MouseSensitivity = 2.0f;
        public float MasterVol = 1.0f;
        public float SfxVol = 0.85f;
        public float MusicVol = 0.45f;
    }
}
