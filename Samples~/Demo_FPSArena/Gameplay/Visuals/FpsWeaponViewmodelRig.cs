using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    /// <summary>
    /// Procedural first-person weapon viewmodel driven strictly by FpsCombatSystem.Tick (0 Update() calls!).
    /// Handles Recoil Kick + Recovery, Walk Bob, ADS alignment, Reload Tilt, and Muzzle Flash.
    /// </summary>
    public sealed class FpsWeaponViewmodelRig : MonoBehaviour
    {
        [SerializeField] private Transform _weaponPivot;
        [SerializeField] private Transform _muzzlePoint;
        [SerializeField] private Light _muzzleLight;
        [SerializeField] private GameObject _muzzleFlashQuad;
        [SerializeField] private Transform _barrelTransform;
        [SerializeField] private Transform _scopeTransform;
        [SerializeField] private Renderer _accentRenderer;

        private readonly Vector3 _hipOffset = new(0.24f, -0.22f, 0.44f);
        private readonly Vector3 _adsOffset = new(0.0f, -0.145f, 0.34f);

        private float _adsWeight;
        private float _bobPhase;
        private float _recoilKickZ;
        private float _recoilPitch;
        private float _recoilRoll;
        private float _muzzleTimer;

        public Vector3 MuzzleWorldPosition => _muzzlePoint != null ? _muzzlePoint.position : transform.position + transform.forward * 0.65f;

        public void BindParts(
            Transform pivot,
            Transform muzzlePoint,
            Light muzzleLight,
            GameObject muzzleQuad,
            Transform barrel,
            Transform scope,
            Renderer accentRend)
        {
            _weaponPivot = pivot;
            _muzzlePoint = muzzlePoint;
            _muzzleLight = muzzleLight;
            _muzzleFlashQuad = muzzleQuad;
            _barrelTransform = barrel;
            _scopeTransform = scope;
            _accentRenderer = accentRend;
            SetMuzzleFlash(false);
        }

        public void ApplyWeaponStyle(WeaponConfig cfg)
        {
            if (cfg == null) return;

            if (_barrelTransform != null)
            {
                if (cfg.Id == "sniper") _barrelTransform.localScale = new Vector3(0.045f, 0.045f, 0.72f);
                else if (cfg.Id == "smg") _barrelTransform.localScale = new Vector3(0.055f, 0.055f, 0.34f);
                else if (cfg.Id == "shotgun") _barrelTransform.localScale = new Vector3(0.072f, 0.068f, 0.56f);
                else _barrelTransform.localScale = new Vector3(0.052f, 0.052f, 0.52f);
            }

            if (_scopeTransform != null)
                _scopeTransform.gameObject.SetActive(cfg.Id == "sniper" || cfg.Id == "rifle");

            if (_accentRenderer != null)
                _accentRenderer.material.color = cfg.TracerColor;
        }

        public void KickRecoil(float pitchKick, float yawKick)
        {
            _recoilKickZ = Mathf.Clamp(_recoilKickZ + 0.055f + pitchKick * 0.014f, 0f, 0.16f);
            _recoilPitch = Mathf.Clamp(_recoilPitch + pitchKick * 3.2f, 0f, 18f);
            _recoilRoll = Mathf.Clamp(_recoilRoll + UnityEngine.Random.Range(-1f, 1f) * yawKick * 2.5f, -8f, 8f);
            _muzzleTimer = 0.048f;
            SetMuzzleFlash(true);
        }

        public void TickRig(float dt, float horizontalSpeed, bool isGrounded, bool isAds, bool isReloading, float reloadProgress)
        {
            if (_weaponPivot == null) return;

            float adsTarget = isAds && !isReloading ? 1f : 0f;
            _adsWeight = Mathf.Lerp(_adsWeight, adsTarget, 1f - Mathf.Exp(-14f * dt));

            // Walk bob
            float bobAmp = isGrounded && horizontalSpeed > 0.25f ? Mathf.Clamp01(horizontalSpeed / 7f) : 0f;
            float bobScale = Mathf.Lerp(1f, 0.22f, _adsWeight);
            _bobPhase += dt * (7.5f + horizontalSpeed * 0.75f);
            float bobX = Mathf.Sin(_bobPhase) * 0.012f * bobAmp * bobScale;
            float bobY = Mathf.Abs(Mathf.Cos(_bobPhase)) * 0.014f * bobAmp * bobScale;

            // Spring recoil recovery
            float recDecay = Mathf.Exp(-14f * dt);
            _recoilKickZ *= recDecay;
            _recoilPitch *= recDecay;
            _recoilRoll *= recDecay;

            // Reload dip & roll arc
            float reloadSin = isReloading ? Mathf.Sin(Mathf.Clamp01(reloadProgress) * Mathf.PI) : 0f;
            float reloadDipY = -0.14f * reloadSin;
            float reloadPitch = 28f * reloadSin;
            float reloadRoll = -32f * reloadSin;

            Vector3 basePos = Vector3.Lerp(_hipOffset, _adsOffset, _adsWeight);
            _weaponPivot.localPosition = basePos + new Vector3(bobX, bobY + reloadDipY, -_recoilKickZ);
            _weaponPivot.localRotation = Quaternion.Euler(-_recoilPitch + reloadPitch, 0f, _recoilRoll + reloadRoll);

            if (_muzzleTimer > 0f)
            {
                _muzzleTimer -= dt;
                if (_muzzleTimer <= 0f)
                    SetMuzzleFlash(false);
            }
        }

        private void SetMuzzleFlash(bool active)
        {
            if (_muzzleLight != null) _muzzleLight.enabled = active;
            if (_muzzleFlashQuad != null) _muzzleFlashQuad.SetActive(active);
        }
    }
}
