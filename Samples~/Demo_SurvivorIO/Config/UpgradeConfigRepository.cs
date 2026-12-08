using System.Collections.Generic;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class UpgradeConfigRepository : IConfigRepository<string, UpgradeConfig>
    {
        public const string WeaponKunai = "kunai";
        public const string WeaponSawblades = "sawblades";
        public const string WeaponLightning = "lightning";
        public const string WeaponFireball = "fireball";

        public const string PassiveSwiftBoots = "swift_boots";
        public const string PassiveVitality = "vitality";
        public const string PassiveMagnet = "magnet";
        public const string PassivePowerCore = "power_core";

        public const string ConsumableGoldPouch = "gold_pouch";
        public const string ConsumableMedRoast = "med_roast";

        private readonly Dictionary<string, UpgradeConfig> _map = new()
        {
            // 4 Distinct Weapons (Lv 1..5 + Lv 6 Evolution)
            [WeaponKunai] = new UpgradeConfig(
                WeaponKunai,
                "Auto-Aim Kunai",
                "+1 Kunai fan shot, faster fire rate & higher damage",
                UpgradeEffectType.WeaponKunai,
                1f,
                UpgradeCategory.Weapon,
                6,
                new Color(0.20f, 0.72f, 0.96f),
                "Spirit Shuriken"),

            [WeaponSawblades] = new UpgradeConfig(
                WeaponSawblades,
                "Orbiting Sawblades",
                "Spinning razor blades orbit you & slice nearby foes",
                UpgradeEffectType.WeaponSawblades,
                1f,
                UpgradeCategory.Weapon,
                6,
                new Color(0.96f, 0.56f, 0.16f),
                "Phantom Chakram"),

            [WeaponLightning] = new UpgradeConfig(
                WeaponLightning,
                "Chain Lightning",
                "Calls down sky bolts that zap & chain across enemies",
                UpgradeEffectType.WeaponLightning,
                1f,
                UpgradeCategory.Weapon,
                6,
                new Color(0.42f, 0.85f, 1.00f),
                "Thunderstorm Emitter"),

            [WeaponFireball] = new UpgradeConfig(
                WeaponFireball,
                "Explosive Fireball",
                "Launches blazing orbs at dense clusters for AoE blast",
                UpgradeEffectType.WeaponFireball,
                1f,
                UpgradeCategory.Weapon,
                6,
                new Color(0.95f, 0.28f, 0.18f),
                "Inferno Nova"),

            // 4 Passives (Lv 1..5)
            [PassiveSwiftBoots] = new UpgradeConfig(
                PassiveSwiftBoots,
                "Swift Boots",
                "+14% Movement Speed to kite & dodge telegraphs",
                UpgradeEffectType.MoveSpeedUp,
                0.14f,
                UpgradeCategory.Passive,
                5,
                new Color(0.28f, 0.84f, 0.54f)),

            [PassiveVitality] = new UpgradeConfig(
                PassiveVitality,
                "Vitality Surge",
                "+25 Max HP & immediately restore 40% HP",
                UpgradeEffectType.HealAndMaxHp,
                25f,
                UpgradeCategory.Passive,
                5,
                new Color(0.92f, 0.30f, 0.44f)),

            [PassiveMagnet] = new UpgradeConfig(
                PassiveMagnet,
                "Magnetic Core",
                "+35% XP Gem & Pickup pull radius",
                UpgradeEffectType.MagnetUp,
                0.35f,
                UpgradeCategory.Passive,
                5,
                new Color(0.68f, 0.44f, 0.96f)),

            [PassivePowerCore] = new UpgradeConfig(
                PassivePowerCore,
                "Power Core",
                "+18% Global Weapon Damage across all arsenal",
                UpgradeEffectType.DamageUp,
                0.18f,
                UpgradeCategory.Passive,
                5,
                new Color(0.96f, 0.78f, 0.20f))
        };

        private readonly UpgradeConfig[] _fallbackConsumables =
        {
            new UpgradeConfig(
                ConsumableGoldPouch,
                "Gold Pouch",
                "+60 Bonus Gold for Meta Talent Shop",
                UpgradeEffectType.GoldBonus,
                60f,
                UpgradeCategory.Consumable,
                999,
                new Color(0.96f, 0.80f, 0.20f)),
            new UpgradeConfig(
                ConsumableMedRoast,
                "Field Ration",
                "Restore 40% Max HP immediately",
                UpgradeEffectType.EmergencyHeal,
                0.40f,
                UpgradeCategory.Consumable,
                999,
                new Color(0.32f, 0.88f, 0.42f))
        };

        public int Count => _map.Count;
        public bool TryGet(string id, out UpgradeConfig config) => _map.TryGetValue(id, out config);
        public UpgradeConfig GetOrThrow(string id) => _map[id];
        public IReadOnlyCollection<UpgradeConfig> GetAll() => _map.Values;

        public List<UpgradeConfig> DraftChoices(SurvivorRunState state, int count = 3, HashSet<string> excludeIds = null)
        {
            var candidates = new List<UpgradeConfig>(10);
            var weights = new List<float>(10);

            foreach (var cfg in _map.Values)
            {
                int curLevel = state != null ? state.GetUpgradeLevel(cfg.Id) : 0;
                if (curLevel >= cfg.MaxLevel) continue;
                if (excludeIds != null && excludeIds.Contains(cfg.Id)) continue;

                float w = 1.0f;
                if (cfg.IsEvolutionStep(curLevel)) w = 5.0f;
                else if (cfg.Category == UpgradeCategory.Weapon && curLevel == 0) w = 2.0f;
                else if (curLevel > 0) w = 1.8f;

                candidates.Add(cfg);
                weights.Add(w);
            }

            // If exclusion filtered too many out, retry without exclusion
            if (candidates.Count < count && excludeIds != null && excludeIds.Count > 0)
            {
                candidates.Clear();
                weights.Clear();
                foreach (var cfg in _map.Values)
                {
                    int curLevel = state != null ? state.GetUpgradeLevel(cfg.Id) : 0;
                    if (curLevel >= cfg.MaxLevel) continue;

                    float w = cfg.IsEvolutionStep(curLevel) ? 5.0f : (curLevel > 0 ? 1.8f : 1.4f);
                    candidates.Add(cfg);
                    weights.Add(w);
                }
            }

            var result = new List<UpgradeConfig>(count);
            for (int i = 0; i < count && candidates.Count > 0; i++)
            {
                float totalW = 0f;
                for (int k = 0; k < weights.Count; k++) totalW += weights[k];
                float roll = UnityEngine.Random.Range(0f, totalW);
                int pick = 0;
                float accum = 0f;
                for (int k = 0; k < weights.Count; k++)
                {
                    accum += weights[k];
                    if (roll <= accum) { pick = k; break; }
                }

                result.Add(candidates[pick]);
                candidates.RemoveAt(pick);
                weights.RemoveAt(pick);
            }

            // Fallback consumables if everything is maxed out
            int fallbackIdx = 0;
            while (result.Count < count && fallbackIdx < _fallbackConsumables.Length)
            {
                result.Add(_fallbackConsumables[fallbackIdx++]);
            }

            return result;
        }
    }
}
