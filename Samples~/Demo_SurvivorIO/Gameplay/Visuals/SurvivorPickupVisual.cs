using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorPickupVisual : MonoBehaviour, IPoolable
    {
        public FieldPickupType PickupType;
        public int Value;
        public float BobPhase;

        private Renderer _renderer;
        private MaterialPropertyBlock _mpb;
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        public void SetTint(Color color)
        {
            if (_renderer == null) _renderer = GetComponentInChildren<Renderer>();
            if (_renderer == null) return;
            _mpb ??= new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(_mpb);
            _mpb.SetColor(ColorId, color);
            _mpb.SetColor(BaseColorId, color);
            _renderer.SetPropertyBlock(_mpb);
        }

        public void OnSpawned()
        {
            BobPhase = UnityEngine.Random.Range(0f, 6.28f);
        }

        public void OnDespawned() { }
    }
}
