using GameCore.Pooling;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorBulletVisual : PooledEntityBase
    {
        public Vector3 Velocity;
        public float Life;
        public int Damage;
        public bool IsCrit;
        public int PierceLeft;
        public bool IsFireball;
        public float BlastRadius;
        public bool IsEnemyOrb;
        public uint LastHitGeneration;

        public override void OnSpawned()
        {
            base.OnSpawned();
            PierceLeft = 0;
            IsFireball = false;
            BlastRadius = 0f;
            IsEnemyOrb = false;
            IsCrit = false;
            LastHitGeneration = 0;
        }

        public override void OnDespawned()
        {
            base.OnDespawned();
            Velocity = Vector3.zero;
            Life = 0f;
        }
    }
}
