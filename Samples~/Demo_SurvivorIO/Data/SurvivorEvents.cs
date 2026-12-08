using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public readonly struct SurvivorLevelUpEvent : IEvent
    {
        public readonly int NewLevel;
        public SurvivorLevelUpEvent(int newLevel) => NewLevel = newLevel;
    }

    public readonly struct SurvivorWaveStartedEvent : IEvent
    {
        public readonly int WaveNumber;
        public readonly bool IsBossWave;
        public SurvivorWaveStartedEvent(int wave, bool boss)
        {
            WaveNumber = wave;
            IsBossWave = boss;
        }
    }

    public readonly struct SurvivorBossSpawnedEvent : IEvent
    {
        public readonly string BossName;
        public readonly int MaxHp;
        public readonly int WaveNumber;

        public SurvivorBossSpawnedEvent(string bossName, int maxHp, int waveNumber)
        {
            BossName = bossName;
            MaxHp = maxHp;
            WaveNumber = waveNumber;
        }
    }

    public readonly struct SurvivorDamageDealtEvent : IEvent
    {
        public readonly Vector3 WorldPosition;
        public readonly int Amount;
        public readonly bool IsCrit;
        public readonly bool IsPlayerHit;
        public readonly bool IsHeal;

        public SurvivorDamageDealtEvent(Vector3 worldPosition, int amount, bool isCrit = false, bool isPlayerHit = false, bool isHeal = false)
        {
            WorldPosition = worldPosition;
            Amount = amount;
            IsCrit = isCrit;
            IsPlayerHit = isPlayerHit;
            IsHeal = isHeal;
        }
    }

    public readonly struct SurvivorRunEndedEvent : IEvent
    {
        public readonly bool IsVictory;
        public readonly int Kills;
        public readonly int Wave;
        public readonly float ElapsedSeconds;
        public readonly int GoldEarned;
        public readonly bool IsNewRecord;

        public SurvivorRunEndedEvent(bool isVictory, int kills, int wave, float elapsedSeconds, int goldEarned, bool isNewRecord)
        {
            IsVictory = isVictory;
            Kills = kills;
            Wave = wave;
            ElapsedSeconds = elapsedSeconds;
            GoldEarned = goldEarned;
            IsNewRecord = isNewRecord;
        }
    }
}
