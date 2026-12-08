using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    public sealed class FpsBotVisual : MonoBehaviour, IPoolable
    {
        public string BotName = "Bot";
        public int BotIndex;
        public int Hp = 100;
        public int MaxHp = 100;
        public int AmmoInMag = 24;
        public float SpawnInvulnTimer;
        public float MuzzleFlashTimer;

        [SerializeField] private Transform _muzzlePoint;
        [SerializeField] private Light _muzzleFlashLight;
        [SerializeField] private GameObject _muzzleFlashMesh;
        [SerializeField] private Transform _hpBarRoot;
        [SerializeField] private Transform _hpBarFill;
        [SerializeField] private Renderer _hpBarFillRenderer;
        [SerializeField] private Renderer _bodyRenderer;
        [SerializeField] private Renderer _headRenderer;
        [SerializeField] private GameObject _visualRoot;
        [SerializeField] private Collider[] _hitColliders;

        private Vector3 _hpBarBaseScale = Vector3.one;
        private bool _cachedScale;
        private MaterialPropertyBlock _mpb;
        private bool _wasInvulnVisual;

        public Vector3 MuzzlePosition => _muzzlePoint != null ? _muzzlePoint.position : transform.position + Vector3.up * 1.35f + transform.forward * 0.55f;
        public Vector3 EyePosition => transform.position + Vector3.up * 1.55f;

        public void BindReferences(
            Transform muzzlePoint,
            Light muzzleLight,
            GameObject muzzleMesh,
            Transform hpBarRoot,
            Transform hpBarFill,
            Renderer hpFillRend,
            Renderer bodyRend,
            Renderer headRend,
            GameObject visualRoot)
        {
            _muzzlePoint = muzzlePoint;
            _muzzleFlashLight = muzzleLight;
            _muzzleFlashMesh = muzzleMesh;
            _hpBarRoot = hpBarRoot;
            _hpBarFill = hpBarFill;
            _hpBarFillRenderer = hpFillRend;
            _bodyRenderer = bodyRend;
            _headRenderer = headRend;
            _visualRoot = visualRoot;
            CacheHitboxes();
        }

        public void CacheHitboxes()
        {
            var boxes = GetComponentsInChildren<FpsHitbox>(true);
            for (int i = 0; i < boxes.Length; i++)
                boxes[i].OwnerBot = this;

            _hitColliders = GetComponentsInChildren<Collider>(true);
            if (_hpBarFill != null && !_cachedScale)
            {
                _hpBarBaseScale = _hpBarFill.localScale;
                _cachedScale = true;
            }
        }

        public void SetAliveVisuals(bool alive)
        {
            if (_visualRoot != null)
                _visualRoot.SetActive(alive);

            if (_hpBarRoot != null)
                _hpBarRoot.gameObject.SetActive(alive);

            if (_hitColliders == null || _hitColliders.Length == 0)
                CacheHitboxes();

            if (_hitColliders != null)
            {
                for (int i = 0; i < _hitColliders.Length; i++)
                {
                    if (_hitColliders[i] != null)
                        _hitColliders[i].enabled = alive;
                }
            }

            if (!alive)
                SetMuzzleFlashActive(false);
        }

        public void TriggerMuzzleFlash()
        {
            MuzzleFlashTimer = 0.055f;
            SetMuzzleFlashActive(true);
        }

        public void TickVisualEffects(float dt, Transform cameraTransform)
        {
            if (MuzzleFlashTimer > 0f)
            {
                MuzzleFlashTimer -= dt;
                if (MuzzleFlashTimer <= 0f)
                    SetMuzzleFlashActive(false);
            }

            if (SpawnInvulnTimer > 0f)
            {
                SpawnInvulnTimer = Mathf.Max(0f, SpawnInvulnTimer - dt);
                ApplyInvulnHighlight(true);
            }
            else if (_wasInvulnVisual)
            {
                ApplyInvulnHighlight(false);
            }

            if (_hpBarRoot != null && cameraTransform != null && _hpBarRoot.gameObject.activeSelf)
            {
                Vector3 toCam = cameraTransform.position - _hpBarRoot.position;
                toCam.y = 0f;
                if (toCam.sqrMagnitude > 0.001f)
                    _hpBarRoot.rotation = Quaternion.LookRotation(-toCam.normalized, Vector3.up);
            }
        }

        public void RefreshHealthBar()
        {
            if (_hpBarFill == null) return;
            if (!_cachedScale)
            {
                _hpBarBaseScale = _hpBarFill.localScale;
                _cachedScale = true;
            }

            float ratio = MaxHp > 0 ? Mathf.Clamp01((float)Hp / MaxHp) : 0f;
            _hpBarFill.localScale = new Vector3(_hpBarBaseScale.x * ratio, _hpBarBaseScale.y, _hpBarBaseScale.z);
            _hpBarFill.localPosition = new Vector3((ratio - 1f) * _hpBarBaseScale.x * 0.5f, 0f, -0.01f);

            if (_hpBarFillRenderer != null)
                _hpBarFillRenderer.material.color = Color.Lerp(new Color(0.95f, 0.2f, 0.2f), new Color(0.2f, 0.92f, 0.42f), ratio);
        }

        private void ApplyInvulnHighlight(bool active)
        {
            if (_wasInvulnVisual == active) return;
            _wasInvulnVisual = active;
            if (_mpb == null) _mpb = new MaterialPropertyBlock();

            if (_bodyRenderer != null)
            {
                _mpb.Clear();
                if (active) _mpb.SetColor("_Color", new Color(0.35f, 0.72f, 1f, 1f));
                _bodyRenderer.SetPropertyBlock(active ? _mpb : null);
            }

            if (_headRenderer != null)
            {
                _mpb.Clear();
                if (active) _mpb.SetColor("_Color", new Color(0.55f, 0.92f, 1f, 1f));
                _headRenderer.SetPropertyBlock(active ? _mpb : null);
            }
        }

        private void SetMuzzleFlashActive(bool active)
        {
            if (_muzzleFlashLight != null) _muzzleFlashLight.enabled = active;
            if (_muzzleFlashMesh != null) _muzzleFlashMesh.SetActive(active);
        }

        public void OnSpawned()
        {
            CacheHitboxes();
            Hp = MaxHp;
            AmmoInMag = 24;
            SpawnInvulnTimer = 1.5f;
            MuzzleFlashTimer = 0f;
            SetAliveVisuals(true);
            SetMuzzleFlashActive(false);
            RefreshHealthBar();
        }

        public void OnDespawned()
        {
            Hp = 0;
            MuzzleFlashTimer = 0f;
            SetMuzzleFlashActive(false);
            ApplyInvulnHighlight(false);
        }
    }
}
