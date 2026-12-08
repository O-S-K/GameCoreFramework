using System;
using System.Collections.Generic;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public enum EnemyArchetype : byte
    {
        Swarmer = 0,
        Charger = 1,
        RangedSpitter = 2,
        Boss = 3
    }

    public enum FieldPickupType : byte
    {
        MagnetOrb = 0,
        Medkit = 1,
        ScreenClearBomb = 2,
        GoldCoin = 3
    }

    public sealed class SurvivorRunState : IDisposable
    {
        public const float BaseMoveSpeed = 8.2f;
        public const float BasePickupRadius = 4.2f;
        public const int BaseMaxHp = 100;

        public readonly ReactiveValue<int> Hp = new(BaseMaxHp);
        public readonly ReactiveValue<int> MaxHp = new(BaseMaxHp);
        public readonly ReactiveValue<int> Level = new(1);
        public readonly ReactiveValue<int> Xp = new(0);
        public readonly ReactiveValue<int> XpToNext = new(6);
        public readonly ReactiveValue<int> Kills = new(0);
        public readonly ReactiveValue<int> Wave = new(1);
        public readonly ReactiveValue<float> ElapsedSeconds = new(0f);
        public readonly ReactiveValue<int> GoldThisRun = new(0);
        public readonly ReactiveValue<bool> BossActive = new(false);
        public readonly ReactiveValue<string> BossName = new(string.Empty);
        public readonly ReactiveValue<int> BossHp = new(0);
        public readonly ReactiveValue<int> BossMaxHp = new(1);
        public readonly ReactiveValue<int> RerollsLeft = new(2);
        public readonly ReactiveValue<int> WeaponRevision = new(0);
        public readonly ReactiveValue<int> MetaRevision = new(0);

        private readonly Dictionary<string, int> _upgradeLevels = new(12);

        public IReadOnlyDictionary<string, int> WeaponLevels => _upgradeLevels;

        public float MoveSpeed = BaseMoveSpeed;
        public float FireRate = 2.4f;
        public int ProjectileCount = 1;
        public int BulletDamage = 26;
        public float PickupRadius = BasePickupRadius;
        public float GlobalDamageMultiplier = 1f;
        public int BonusMaxHpFromRun;
        public float RunSpeedMultiplier = 1f;
        public float RunMagnetMultiplier = 1f;
        public float RunDamageMultiplier = 1f;

        public SurvivorMetaSaveData MetaSave = new();

        public SurvivorRunState()
        {
            _upgradeLevels[UpgradeConfigRepository.WeaponKunai] = 1;
            RecalculateDerivedStats(healDeltaHp: false);
        }

        public int GetUpgradeLevel(string id) =>
            !string.IsNullOrEmpty(id) && _upgradeLevels.TryGetValue(id, out int lv) ? lv : 0;

        public int GetWeaponLevel(string weaponId) => GetUpgradeLevel(weaponId);

        public void SetWeaponLevelForTest(string weaponId, int level)
        {
            if (string.IsNullOrEmpty(weaponId)) return;
            _upgradeLevels[weaponId] = Mathf.Clamp(level, 0, 6);
            RecalculateDerivedStats(healDeltaHp: false);
            WeaponRevision.Value++;
        }

        public void ApplyMetaTalents()
        {
            RecalculateDerivedStats(healDeltaHp: true);
            MetaRevision.Value++;
        }

        public void ResetForNewRun()
        {
            _upgradeLevels.Clear();
            _upgradeLevels[UpgradeConfigRepository.WeaponKunai] = 1;

            BonusMaxHpFromRun = 0;
            RunSpeedMultiplier = 1f;
            RunMagnetMultiplier = 1f;
            RunDamageMultiplier = 1f;

            RecalculateDerivedStats(healDeltaHp: false);
            Hp.Value = MaxHp.Value;
            Level.Value = 1;
            Xp.Value = 0;
            XpToNext.Value = ComputeXpRequired(1);
            Kills.Value = 0;
            Wave.Value = 1;
            ElapsedSeconds.Value = 0f;
            GoldThisRun.Value = 0;
            BossActive.Value = false;
            BossName.Value = string.Empty;
            BossHp.Value = 0;
            BossMaxHp.Value = 1;
            RerollsLeft.Value = 2;
            WeaponRevision.Value++;
        }

        public static int ComputeXpRequired(int currentLevel)
        {
            int l = Mathf.Max(1, currentLevel);
            return Mathf.RoundToInt(6 + (l - 1) * 5 + Mathf.Pow(l - 1, 1.45f) * 1.5f);
        }

        public void ApplyUpgrade(UpgradeConfig cfg)
        {
            if (cfg == null) return;

            int cur = GetUpgradeLevel(cfg.Id);
            int next = cfg.Category == UpgradeCategory.Consumable ? cur + 1 : Mathf.Min(cfg.MaxLevel, cur + 1);
            _upgradeLevels[cfg.Id] = next;

            switch (cfg.Effect)
            {
                case UpgradeEffectType.WeaponKunai:
                case UpgradeEffectType.WeaponSawblades:
                case UpgradeEffectType.WeaponLightning:
                case UpgradeEffectType.WeaponFireball:
                    break;

                case UpgradeEffectType.FireRateUp:
                    FireRate *= (1f + cfg.Value);
                    break;

                case UpgradeEffectType.MultiShot:
                    ProjectileCount += Mathf.Max(1, Mathf.RoundToInt(cfg.Value));
                    break;

                case UpgradeEffectType.MoveSpeedUp:
                    RunSpeedMultiplier += cfg.Value;
                    break;

                case UpgradeEffectType.DamageUp:
                    RunDamageMultiplier += cfg.Value;
                    break;

                case UpgradeEffectType.MagnetUp:
                    RunMagnetMultiplier += cfg.Value;
                    break;

                case UpgradeEffectType.HealAndMaxHp:
                    BonusMaxHpFromRun += Mathf.RoundToInt(cfg.Value);
                    RecalculateDerivedStats(healDeltaHp: false);
                    int healAmt = Mathf.RoundToInt(MaxHp.Value * 0.40f) + Mathf.RoundToInt(cfg.Value);
                    Hp.Value = Mathf.Min(MaxHp.Value, Hp.Value + healAmt);
                    WeaponRevision.Value++;
                    return;

                case UpgradeEffectType.GoldBonus:
                    int bonus = Mathf.RoundToInt(cfg.Value);
                    GoldThisRun.Value += bonus;
                    MetaSave.TotalGold += bonus;
                    MetaRevision.Value++;
                    WeaponRevision.Value++;
                    return;

                case UpgradeEffectType.EmergencyHeal:
                    int emergencyHeal = Mathf.RoundToInt(MaxHp.Value * Mathf.Clamp01(cfg.Value));
                    Hp.Value = Mathf.Min(MaxHp.Value, Hp.Value + emergencyHeal);
                    WeaponRevision.Value++;
                    return;
            }

            RecalculateDerivedStats(healDeltaHp: false);
            WeaponRevision.Value++;
        }

        private void RecalculateDerivedStats(bool healDeltaHp)
        {
            MetaSave ??= new SurvivorMetaSaveData();

            int oldMaxHp = MaxHp.Value;
            int targetMaxHp = BaseMaxHp + MetaSave.GetHpBonus() + BonusMaxHpFromRun;
            MaxHp.Value = Mathf.Max(10, targetMaxHp);
            if (healDeltaHp && targetMaxHp > oldMaxHp)
                Hp.Value = Mathf.Min(MaxHp.Value, Hp.Value + (targetMaxHp - oldMaxHp));
            else if (Hp.Value > MaxHp.Value)
                Hp.Value = MaxHp.Value;

            MoveSpeed = BaseMoveSpeed * (1f + MetaSave.GetSpeedBonus()) * RunSpeedMultiplier;
            PickupRadius = BasePickupRadius * (1f + MetaSave.GetMagnetBonus()) * RunMagnetMultiplier;
            GlobalDamageMultiplier = (1f + MetaSave.GetAtkBonus()) * RunDamageMultiplier;

            int kunaiLv = Mathf.Max(1, GetWeaponLevel(UpgradeConfigRepository.WeaponKunai));
            FireRate = kunaiLv >= 6 ? 7.5f : 2.1f + (kunaiLv - 1) * 0.45f;
            ProjectileCount = kunaiLv >= 6 ? 2 : (kunaiLv >= 5 ? 4 : (kunaiLv >= 3 ? 3 : (kunaiLv >= 2 ? 2 : 1)));
            BulletDamage = Mathf.RoundToInt((22 + (kunaiLv - 1) * 8) * GlobalDamageMultiplier);
        }

        public void Dispose()
        {
            Hp.Dispose();
            MaxHp.Dispose();
            Level.Dispose();
            Xp.Dispose();
            XpToNext.Dispose();
            Kills.Dispose();
            Wave.Dispose();
            ElapsedSeconds.Dispose();
            GoldThisRun.Dispose();
            BossActive.Dispose();
            BossName.Dispose();
            BossHp.Dispose();
            BossMaxHp.Dispose();
            RerollsLeft.Dispose();
            WeaponRevision.Dispose();
            MetaRevision.Dispose();
        }
    }
}
