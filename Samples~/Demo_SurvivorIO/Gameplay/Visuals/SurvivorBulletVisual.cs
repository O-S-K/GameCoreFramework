using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorBulletVisual : MonoBehaviour, IPoolable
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

        public void OnSpawned()
        {
            PierceLeft = 0;
            IsFireball = false;
            BlastRadius = 0f;
            IsEnemyOrb = false;
            IsCrit = false;
            LastHitGeneration = 0;
        }

        public void OnDespawned()
        {
            Velocity = Vector3.zero;
            Life = 0f;
        }
    }
}
