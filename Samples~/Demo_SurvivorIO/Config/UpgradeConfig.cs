using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public enum UpgradeEffectType : byte
    {
        FireRateUp,
        MultiShot,
        MoveSpeedUp,
        DamageUp,
        HealAndMaxHp,
        WeaponKunai,
        WeaponSawblades,
        WeaponLightning,
        WeaponFireball,
        MagnetUp,
        GoldBonus,
        EmergencyHeal
    }

    public enum UpgradeCategory : byte
    {
        Weapon = 0,
        Passive = 1,
        Consumable = 2
    }

    public sealed class UpgradeConfig : IConfigRecord<string>
    {
        public string Id { get; }
        public string Title { get; }
        public string EvolvedTitle { get; }
        public string Description { get; }
        public UpgradeEffectType Effect { get; }
        public UpgradeCategory Category { get; }
        public float Value { get; }
        public int MaxLevel { get; }
        public Color AccentColor { get; }

        public UpgradeConfig(string id, string title, string desc, UpgradeEffectType effect, float value)
            : this(id, title, desc, effect, value, UpgradeCategory.Passive, 5, new Color(0.24f, 0.56f, 0.88f), null)
        {
        }

        public UpgradeConfig(
            string id,
            string title,
            string desc,
            UpgradeEffectType effect,
            float value,
            UpgradeCategory category,
            int maxLevel,
            Color accentColor,
            string evolvedTitle = null)
        {
            Id = id;
            Title = title;
            Description = desc;
            Effect = effect;
            Value = value;
            Category = category;
            MaxLevel = Mathf.Max(1, maxLevel);
            AccentColor = accentColor;
            EvolvedTitle = string.IsNullOrEmpty(evolvedTitle) ? title : evolvedTitle;
        }

        public bool IsEvolutionStep(int currentLevel) =>
            Category == UpgradeCategory.Weapon && MaxLevel >= 6 && currentLevel == 5;

        public string GetDisplayTitle(int currentLevel) =>
            IsEvolutionStep(currentLevel) ? EvolvedTitle : Title;

        public string GetLevelBadge(int currentLevel)
        {
            if (Category == UpgradeCategory.Consumable)
                return "BONUS";
            if (currentLevel <= 0)
                return "NEW  ->  LV 1";
            if (IsEvolutionStep(currentLevel))
                return "LV 5  ->  EVO!";
            int next = Mathf.Min(MaxLevel, currentLevel + 1);
            return $"LV {currentLevel}  ->  LV {next}";
        }

        public string GetDynamicDescription(int currentLevel)
        {
            if (IsEvolutionStep(currentLevel))
            {
                return Id switch
                {
                    "kunai" => "EVOLUTION! Rapid-fire piercing Spirit Shuriken barrage!",
                    "sawblades" => "EVOLUTION! 6 hyper-speed Phantom Chakrams shred everything!",
                    "lightning" => "EVOLUTION! Thunderstorm Emitter calls 4 massive chain bolts!",
                    "fireball" => "EVOLUTION! Inferno Nova launches triple mega-blast fireballs!",
                    _ => Description
                };
            }

            return Description;
        }
    }
}
