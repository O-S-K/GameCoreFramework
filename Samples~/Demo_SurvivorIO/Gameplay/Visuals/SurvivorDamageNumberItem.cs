using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;
using UnityEngine;
using UnityEngine.UI;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorDamageNumberItem : MonoBehaviour, IPoolable, ISwapBackItem
    {
        [SerializeField] private Text _label;

        public Vector3 WorldPos;
        public float Elapsed;
        public float Duration = 0.65f;
        public float RiseSpeed = 1.6f;
        public float BaseScale = 1f;
        public Color BaseColor = Color.white;
        public RectTransform Rect;
        public int SwapIndex { get; set; } = -1;

        private CanvasRenderer _canvasRenderer;
        private float _lastScale = -1f;
        private float _lastAlpha = -1f;

        public void EnsureBuilt()
        {
            if (Rect == null) Rect = GetComponent<RectTransform>();
            if (Rect == null) Rect = gameObject.AddComponent<RectTransform>();
            Rect.sizeDelta = new Vector2(140f, 40f);

            if (_label == null) _label = GetComponent<Text>();
            if (_label == null) _label = gameObject.AddComponent<Text>();
            _label.font = SurvivorUiHelpers.GetFont();
            _label.fontSize = 24;
            _label.fontStyle = FontStyle.Bold;
            _label.alignment = TextAnchor.MiddleCenter;
            _label.raycastTarget = false;
            _label.horizontalOverflow = HorizontalWrapMode.Overflow;
            _label.verticalOverflow = VerticalWrapMode.Overflow;

            if (_canvasRenderer == null) _canvasRenderer = _label.canvasRenderer;

            // Lightweight single-pass Shadow (2x verts) instead of heavy 4-pass Outline (5x verts!)
            var shadow = GetComponent<Shadow>();
            if (shadow == null)
            {
                shadow = gameObject.AddComponent<Shadow>();
                shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
                shadow.effectDistance = new Vector2(1.5f, -1.5f);
            }
        }

        public void Setup(Vector3 worldPos, int amount, bool isCrit, bool isPlayerHit, bool isHeal)
        {
            EnsureBuilt();
            WorldPos = worldPos + new Vector3(UnityEngine.Random.Range(-0.35f, 0.35f), 0f, UnityEngine.Random.Range(-0.25f, 0.25f));
            Elapsed = 0f;
            Duration = isCrit ? 0.78f : 0.62f;
            RiseSpeed = isCrit ? 2.1f : 1.5f;

            _label.text = SurvivorDamageStringCache.Get(amount, isCrit, isPlayerHit, isHeal);
            if (isHeal)
            {
                BaseColor = new Color(0.30f, 0.96f, 0.45f, 1f);
                BaseScale = 1.15f;
            }
            else if (isPlayerHit)
            {
                BaseColor = new Color(1.00f, 0.24f, 0.24f, 1f);
                BaseScale = 1.25f;
            }
            else if (isCrit)
            {
                BaseColor = new Color(1.00f, 0.84f, 0.14f, 1f);
                BaseScale = 1.32f;
            }
            else
            {
                BaseColor = Color.white;
                BaseScale = 0.95f;
            }

            _label.color = BaseColor;
            _lastScale = BaseScale;
            _lastAlpha = 1f;
            if (_canvasRenderer != null) _canvasRenderer.SetAlpha(1f);
            Rect.localScale = Vector3.one * BaseScale;
        }

        public void SetVisualState(Vector2 screenPos, float alpha, float scaleMultiplier)
        {
            if (Rect != null)
            {
                Rect.position = screenPos;
                float targetScale = BaseScale * scaleMultiplier;
                if (Mathf.Abs(targetScale - _lastScale) > 0.002f)
                {
                    _lastScale = targetScale;
                    Rect.localScale = new Vector3(targetScale, targetScale, targetScale);
                }
            }
            if (_canvasRenderer != null && Mathf.Abs(alpha - _lastAlpha) > 0.01f)
            {
                _lastAlpha = alpha;
                _canvasRenderer.SetAlpha(alpha);
            }
        }

        public void OnSpawned()
        {
            EnsureBuilt();
            Elapsed = 0f;
        }

        public void OnDespawned()
        {
            Elapsed = 0f;
        }
    }
}
