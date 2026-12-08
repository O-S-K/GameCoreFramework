using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    public sealed class WeaponConfig : IConfigRecord<string>
    {
        public string Id { get; }
        public string DisplayName { get; }
        public float FireRate { get; }
        public int Damage { get; }
        public float HeadshotMultiplier { get; }
        public int MagazineSize { get; }
        public int ReserveAmmo { get; }
        public float ReloadSeconds { get; }
        public float SpreadDegrees { get; }
        public float AdsSpreadDegrees { get; }
        public float RecoilKickPitch { get; }
        public float RecoilKickYaw { get; }
        public float Range { get; }
        public int CreditCost { get; }
        public int KillReward { get; }
        public int PelletCount { get; }
        public float AdsFov { get; }
        public string SfxId { get; }
        public Color TracerColor { get; }
        public float ProjectileSpeed { get; }

        public WeaponConfig(
            string id,
            string displayName,
            float fireRate,
            int damage,
            float headshotMultiplier,
            int magazineSize,
            int reserveAmmo,
            float reloadSeconds,
            float spreadDegrees,
            float adsSpreadDegrees,
            float recoilKickPitch,
            float recoilKickYaw,
            float range,
            int creditCost,
            int killReward,
            int pelletCount,
            float adsFov,
            string sfxId,
            Color tracerColor,
            float projectileSpeed = 120f)
        {
            Id = id;
            DisplayName = displayName;
            FireRate = fireRate;
            Damage = damage;
            HeadshotMultiplier = headshotMultiplier;
            MagazineSize = magazineSize;
            ReserveAmmo = reserveAmmo;
            ReloadSeconds = reloadSeconds;
            SpreadDegrees = spreadDegrees;
            AdsSpreadDegrees = adsSpreadDegrees;
            RecoilKickPitch = recoilKickPitch;
            RecoilKickYaw = recoilKickYaw;
            Range = range;
            CreditCost = creditCost;
            KillReward = killReward;
            PelletCount = Mathf.Max(1, pelletCount);
            AdsFov = adsFov;
            SfxId = sfxId;
            TracerColor = tracerColor;
            ProjectileSpeed = projectileSpeed;
        }
    }
}
