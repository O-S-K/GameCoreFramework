using System.Collections.Generic;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    public sealed class WeaponConfigRepository : IConfigRepository<string, WeaponConfig>
    {
        public static readonly string[] OrderedIds = { "rifle", "smg", "sniper", "shotgun" };

        private readonly Dictionary<string, WeaponConfig> _map = new()
        {
            ["rifle"] = new WeaponConfig(
                id: "rifle",
                displayName: "M4X Tactical Rifle",
                fireRate: 9.5f,
                damage: 28,
                headshotMultiplier: 2.0f,
                magazineSize: 30,
                reserveAmmo: 90,
                reloadSeconds: 1.85f,
                spreadDegrees: 1.4f,
                adsSpreadDegrees: 0.25f,
                recoilKickPitch: 1.45f,
                recoilKickYaw: 0.55f,
                range: 95f,
                creditCost: 1200,
                killReward: 300,
                pelletCount: 1,
                adsFov: 55f,
                sfxId: "sfx_fps_rifle",
                tracerColor: new Color(1f, 0.88f, 0.32f, 1f),
                projectileSpeed: 110f),

            ["smg"] = new WeaponConfig(
                id: "smg",
                displayName: "Vector-9 SMG",
                fireRate: 14.5f,
                damage: 18,
                headshotMultiplier: 2.0f,
                magazineSize: 36,
                reserveAmmo: 108,
                reloadSeconds: 1.35f,
                spreadDegrees: 2.1f,
                adsSpreadDegrees: 0.65f,
                recoilKickPitch: 0.90f,
                recoilKickYaw: 0.80f,
                range: 55f,
                creditCost: 800,
                killReward: 400,
                pelletCount: 1,
                adsFov: 58f,
                sfxId: "sfx_fps_smg",
                tracerColor: new Color(0.28f, 0.92f, 1f, 1f),
                projectileSpeed: 95f),

            ["sniper"] = new WeaponConfig(
                id: "sniper",
                displayName: "Rail Sniper",
                fireRate: 1.15f,
                damage: 95,
                headshotMultiplier: 2.0f,
                magazineSize: 5,
                reserveAmmo: 20,
                reloadSeconds: 2.35f,
                spreadDegrees: 4.2f,
                adsSpreadDegrees: 0.04f,
                recoilKickPitch: 4.20f,
                recoilKickYaw: 0.65f,
                range: 140f,
                creditCost: 2000,
                killReward: 250,
                pelletCount: 1,
                adsFov: 42f,
                sfxId: "sfx_fps_sniper",
                tracerColor: new Color(0.95f, 0.32f, 1f, 1f),
                projectileSpeed: 180f),

            ["shotgun"] = new WeaponConfig(
                id: "shotgun",
                displayName: "M870 Breach Shotgun",
                fireRate: 1.35f,
                damage: 20,
                headshotMultiplier: 2.0f,
                magazineSize: 6,
                reserveAmmo: 24,
                reloadSeconds: 1.95f,
                spreadDegrees: 5.5f,
                adsSpreadDegrees: 3.9f,
                recoilKickPitch: 3.40f,
                recoilKickYaw: 1.05f,
                range: 32f,
                creditCost: 1000,
                killReward: 450,
                pelletCount: 6,
                adsFov: 62f,
                sfxId: "sfx_fps_shotgun",
                tracerColor: new Color(1f, 0.52f, 0.18f, 1f),
                projectileSpeed: 85f)
        };

        public int Count => _map.Count;
        public bool TryGet(string id, out WeaponConfig config) => _map.TryGetValue(id, out config);
        public WeaponConfig GetOrThrow(string id) => _map[id];
        public IReadOnlyCollection<WeaponConfig> GetAll() => _map.Values;
    }
}
