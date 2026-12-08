using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorTransientVfxVisual : MonoBehaviour, IPoolable
    {
        public float Life;
        public float MaxLife;
        public Vector3 StartScale;
        public Vector3 EndScale;
        public bool AnimateScale;

        private ParticleSystem _ps;
        private Renderer _renderer;
        private MaterialPropertyBlock _mpb;
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int TintColorId = Shader.PropertyToID("_TintColor");

        public void SetTint(Color color)
        {
            if (_renderer == null) _renderer = GetComponentInChildren<Renderer>();
            if (_renderer == null) return;
            _mpb ??= new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(_mpb);
            _mpb.SetColor(ColorId, color);
            _mpb.SetColor(TintColorId, color);
            _renderer.SetPropertyBlock(_mpb);
        }

        public void OnSpawned()
        {
            AnimateScale = false;
            Life = 0.25f;
            MaxLife = 0.25f;
            if (_ps == null) _ps = GetComponentInChildren<ParticleSystem>();
            if (_ps != null)
            {
                _ps.Clear(true);
                _ps.Play(true);
            }
        }

        public void OnDespawned()
        {
            if (_ps != null) _ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }
    }
}
