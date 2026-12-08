using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    public sealed class FpsTracerVisual : MonoBehaviour, IPoolable
    {
        [SerializeField] private LineRenderer _lineRenderer;

        private float _lifeRemaining;
        private float _totalDuration = 0.08f;
        private Color _baseColor = Color.yellow;

        public bool IsExpired => _lifeRemaining <= 0f;

        public void EnsureLineRenderer()
        {
            if (_lineRenderer == null)
                _lineRenderer = GetComponent<LineRenderer>();
        }

        public void Configure(Vector3 start, Vector3 end, Color color, float duration = 0.085f)
        {
            EnsureLineRenderer();
            _baseColor = color;
            _totalDuration = Mathf.Max(0.02f, duration);
            _lifeRemaining = _totalDuration;

            if (_lineRenderer != null)
            {
                _lineRenderer.positionCount = 2;
                _lineRenderer.SetPosition(0, start);
                _lineRenderer.SetPosition(1, end);
                _lineRenderer.startColor = color;
                _lineRenderer.endColor = new Color(color.r, color.g, color.b, 0.25f);
            }
            else
            {
                Vector3 delta = end - start;
                float dist = delta.magnitude;
                transform.position = start + delta * 0.5f;
                if (dist > 0.001f)
                    transform.rotation = Quaternion.LookRotation(delta / dist);
                transform.localScale = new Vector3(0.045f, 0.045f, Mathf.Max(0.1f, dist));
            }
        }

        public void TickVisual(float dt)
        {
            _lifeRemaining -= dt;
            if (_lineRenderer != null)
            {
                float alpha = Mathf.Clamp01(_lifeRemaining / _totalDuration);
                var cStart = new Color(_baseColor.r, _baseColor.g, _baseColor.b, alpha);
                var cEnd = new Color(_baseColor.r, _baseColor.g, _baseColor.b, alpha * 0.2f);
                _lineRenderer.startColor = cStart;
                _lineRenderer.endColor = cEnd;
            }
        }

        public void OnSpawned()
        {
            EnsureLineRenderer();
            _lifeRemaining = 0.085f;
        }

        public void OnDespawned()
        {
            _lifeRemaining = 0f;
        }
    }
}
