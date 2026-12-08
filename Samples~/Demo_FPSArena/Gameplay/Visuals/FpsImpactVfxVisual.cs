using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    public sealed class FpsImpactVfxVisual : MonoBehaviour, IPoolable
    {
        [SerializeField] private ParticleSystem _particles;

        public void OnSpawned()
        {
            if (_particles == null)
                _particles = GetComponentInChildren<ParticleSystem>();

            if (_particles != null)
            {
                _particles.Clear(true);
                _particles.Play(true);
            }
        }

        public void OnDespawned()
        {
            if (_particles != null)
                _particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }
    }
}
