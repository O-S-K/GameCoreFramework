using System;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    public sealed class FpsMatchState : IDisposable
    {
        public const int MaxRadarBots = 8;

        public readonly ReactiveValue<int> PlayerHp = new(100);
        public readonly ReactiveValue<int> PlayerArmor = new(50);
        public readonly ReactiveValue<int> Ammo = new(30);
        public readonly ReactiveValue<int> MaxAmmo = new(30);
        public readonly ReactiveValue<int> ReserveAmmo = new(90);
        public readonly ReactiveValue<float> ReloadProgress = new(0f);
        public readonly ReactiveValue<bool> IsReloading = new(false);
        public readonly ReactiveValue<string> ActiveWeapon = new("M4X Tactical Rifle");
        public readonly ReactiveValue<string> ActiveWeaponId = new("rifle");
        public readonly ReactiveValue<float> CrosshairSpread = new(1.4f);
        public readonly ReactiveValue<int> PlayerScore = new(0);
        public readonly ReactiveValue<int> BotScore = new(0);
        public readonly ReactiveValue<int> Credits = new(1600);
        public readonly ReactiveValue<int> RoundNumber = new(1);
        public readonly ReactiveValue<float> RoundTimerSeconds = new(90f);
        public readonly ReactiveValue<string> PhaseBanner = new("WARMUP");
        public readonly ReactiveList<string> KillFeed = new(16);
        public readonly ReactiveList<FpsScoreboardRow> ScoreboardRows = new(8);
        public readonly ReactiveValue<bool> IsScoreboardOpen = new(false);
        public readonly ReactiveValue<bool> IsBuyMenuOpen = new(false);
        public readonly ReactiveValue<bool> IsPaused = new(false);

        public int TargetScoreToWinRound = 7;
        public FpsCareerSaveData Career = new();
        public FpsSettingsData Settings = new();

        // Zero-alloc radar snapshot updated directly by FpsCombatSystem
        public Vector3 PlayerWorldPos;
        public float PlayerYawDeg;
        public int ActiveBotCount;
        public readonly Vector3[] BotWorldPositions = new Vector3[MaxRadarBots];
        public readonly bool[] BotAliveFlags = new bool[MaxRadarBots];

        public void PushKillFeed(string entry)
        {
            KillFeed.Add(entry);
            if (KillFeed.Count > 6)
                KillFeed.RemoveAt(0);
        }

        public void Dispose()
        {
            PlayerHp.Dispose();
            PlayerArmor.Dispose();
            Ammo.Dispose();
            MaxAmmo.Dispose();
            ReserveAmmo.Dispose();
            ReloadProgress.Dispose();
            IsReloading.Dispose();
            ActiveWeapon.Dispose();
            ActiveWeaponId.Dispose();
            CrosshairSpread.Dispose();
            PlayerScore.Dispose();
            BotScore.Dispose();
            Credits.Dispose();
            RoundNumber.Dispose();
            RoundTimerSeconds.Dispose();
            PhaseBanner.Dispose();
            KillFeed.Dispose();
            ScoreboardRows.Dispose();
            IsScoreboardOpen.Dispose();
            IsBuyMenuOpen.Dispose();
            IsPaused.Dispose();
        }
    }
}
