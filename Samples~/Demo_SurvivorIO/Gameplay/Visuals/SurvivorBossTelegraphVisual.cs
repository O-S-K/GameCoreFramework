using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorBossTelegraphVisual : MonoBehaviour, IPoolable
    {
        [SerializeField] private Transform _outerRing;
        [SerializeField] private Transform _innerFill;

        public void BindParts(Transform outerRing, Transform innerFill)
        {
            _outerRing = outerRing;
            _innerFill = innerFill;
        }

        public void SetProgress(float radius, float normalizedProgress)
        {
            float d = radius * 2f;
            if (_outerRing != null)
                _outerRing.localScale = new Vector3(d, d, 1f);
            else
                transform.localScale = new Vector3(d, 1f, d);

            if (_innerFill != null)
            {
                float fillScale = Mathf.Lerp(0.08f, d, Mathf.Clamp01(normalizedProgress));
                _innerFill.localScale = new Vector3(fillScale, fillScale, 1f);
            }
        }

        public void OnSpawned() { }
        public void OnDespawned() { }
    }
}
