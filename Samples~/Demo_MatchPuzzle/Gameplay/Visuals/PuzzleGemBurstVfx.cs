using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace GameCore.Demo.MatchPuzzle
{
    /// <summary>
    /// Pooled ParticleSystem burst VFX spawned when gems pop or specials detonate.
    /// </summary>
    public sealed class PuzzleGemBurstVfx : MonoBehaviour, IPoolable
    {
        [SerializeField] private ParticleSystem _particles;

        public void BindParticleSystem(ParticleSystem ps) => _particles = ps;

        public void PlayBurst(Color color, float scale = 1f)
        {
            transform.localScale = Vector3.one * scale;
            if (_particles == null) _particles = GetComponent<ParticleSystem>();
            if (_particles == null) return;

            var main = _particles.main;
            main.startColor = new ParticleSystem.MinMaxGradient(color, Color.Lerp(color, Color.white, 0.55f));
            _particles.Clear(true);
            _particles.Play(true);
        }

        public void OnSpawned()
        {
            if (_particles == null) _particles = GetComponent<ParticleSystem>();
        }

        public void OnDespawned()
        {
            if (_particles != null)
                _particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }
    }
}
