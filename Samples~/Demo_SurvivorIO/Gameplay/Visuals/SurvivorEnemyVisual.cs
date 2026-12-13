using GameCore.Pooling;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    // ===========================
    // DUMB POOLABLE VISUALS (0 Update() methods, powered by PooledEntityBase!)
    // ===========================
    public sealed class SurvivorEnemyVisual : PooledEntityBase
    {
        public EnemyArchetype Archetype;
        public int Hp;
        public int MaxHp;
        public float Speed;
        public bool IsBoss;
        public string BossTitle;
        public float ContactRadius = 0.65f;
        public int ContactDamage = 10;
        public int XpDropValue = 1;
        public byte AiState;
        public float StateTimer;
        public float ActionCooldown;
        public float HitFlashTimer;
        public float SawHitCooldown;
        public Vector3 ChargeDir;
        public Vector3 KnockbackVel;
        public Color BaseColor = Color.red;
        public uint GenerationId;
        public SurvivorBossTelegraphVisual ActiveTelegraph;

        public override void OnSpawned()
        {
            base.OnSpawned();
            AiState = 0;
            StateTimer = 0f;
            ActionCooldown = 1.2f;
            HitFlashTimer = 0f;
            SawHitCooldown = 0f;
            ChargeDir = Vector3.zero;
            KnockbackVel = Vector3.zero;
            ActiveTelegraph = null;
        }

        public override void OnDespawned()
        {
            base.OnDespawned();
            Hp = 0;
            ActiveTelegraph = null;
            KnockbackVel = Vector3.zero;
        }
    }
}
