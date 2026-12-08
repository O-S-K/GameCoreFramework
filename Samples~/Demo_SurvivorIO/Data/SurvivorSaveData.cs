using System;
using GameCore.Abstractions;
using GameCore.Storage;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    [Serializable]
    public sealed class SurvivorMetaSaveData : IVersionedData
    {
        public const int CurrentSchemaVersion = 2;
        public const int MaxTalentLevel = 10;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public int BestKills;
        public float BestTimeSeconds;
        public int TotalGold;
        public int HighestWave = 1;

        public int TalentAtkLevel;
        public int TalentHpLevel;
        public int TalentSpeedLevel;
        public int TalentMagnetLevel;

        public static int GetTalentCost(int currentLevel, int baseCost = 50)
        {
            int clamped = Mathf.Clamp(currentLevel, 0, MaxTalentLevel);
            return Mathf.RoundToInt(baseCost * Mathf.Pow(1.45f, clamped));
        }

        public float GetAtkBonus() => TalentAtkLevel * 0.10f;
        public int GetHpBonus() => TalentHpLevel * 20;
        public float GetSpeedBonus() => TalentSpeedLevel * 0.05f;
        public float GetMagnetBonus() => TalentMagnetLevel * 0.15f;
    }

    /// <summary>
    /// Automatically migrates legacy v1 SurvivorMetaSaveData payloads to v2 with Talent fields &amp; BestTimeSeconds.
    /// Registered via container.RegisterCollectionItem&lt;ISaveMigrator&gt;(...).
    /// </summary>
    public sealed class SurvivorMetaV1ToV2Migrator : ISaveMigrator
    {
        public bool CanMigrate(Type dataType, int fromVersion) =>
            dataType == typeof(SurvivorMetaSaveData) && fromVersion < SurvivorMetaSaveData.CurrentSchemaVersion;

        public object Migrate(Type dataType, object data, int fromVersion)
        {
            if (data is not SurvivorMetaSaveData meta) return data;

            meta.BestTimeSeconds = Mathf.Max(meta.BestTimeSeconds, Mathf.Max(0, meta.HighestWave - 1) * 20f);
            meta.TotalGold += 100; // Legacy player migration grant to try the new Meta Talent Shop
            meta.SchemaVersion = SurvivorMetaSaveData.CurrentSchemaVersion;
            return meta;
        }
    }
}
