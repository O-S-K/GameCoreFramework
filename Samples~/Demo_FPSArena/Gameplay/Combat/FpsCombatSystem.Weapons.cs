using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    internal sealed class WeaponAmmoState
    {
        public int InMag;
        public int Reserve;
    }

    public sealed partial class FpsCombatSystem
    {
        public void EquipWeapon(string weaponId)
        {
            if (!_weapons.TryGet(weaponId, out var cfg)) return;

            CancelActiveReload();

            _currentWeapon = cfg;
            if (!_ammoByWeapon.TryGetValue(weaponId, out var ammoState))
            {
                ammoState = new WeaponAmmoState { InMag = cfg.MagazineSize, Reserve = cfg.ReserveAmmo };
                _ammoByWeapon[weaponId] = ammoState;
            }

            _state.ActiveWeaponId.Value = cfg.Id;
            _state.ActiveWeapon.Value = cfg.DisplayName;
            _state.MaxAmmo.Value = cfg.MagazineSize;
            _state.Ammo.Value = ammoState.InMag;
            _state.ReserveAmmo.Value = ammoState.Reserve;
            _state.CrosshairSpread.Value = cfg.SpreadDegrees;

            if (_viewmodelRig != null)
                _viewmodelRig.ApplyWeaponStyle(cfg);
        }

        public bool TryBuyOrEquipWeapon(string weaponId)
        {
            if (!_weapons.TryGet(weaponId, out var cfg)) return false;

            bool needsRefill = !_ammoByWeapon.TryGetValue(weaponId, out var ammo) ||
                               ammo.InMag < cfg.MagazineSize ||
                               ammo.Reserve < cfg.ReserveAmmo;

            int cost = _state.ActiveWeaponId.Value == weaponId && !needsRefill ? 0 : cfg.CreditCost;
            if (_state.Credits.Value < cost)
                return false;

            if (cost > 0)
                _state.Credits.Value -= cost;

            _ammoByWeapon[weaponId] = new WeaponAmmoState
            {
                InMag = cfg.MagazineSize,
                Reserve = cfg.ReserveAmmo
            };
            EquipWeapon(weaponId);
            PlayUiClick();
            return true;
        }

        public bool TryBuyArmor()
        {
            const int armorCost = 200;
            if (_state.Credits.Value < armorCost || _state.PlayerArmor.Value >= 100)
                return false;

            _state.Credits.Value -= armorCost;
            _state.PlayerArmor.Value = Mathf.Min(100, _state.PlayerArmor.Value + 50);
            PlayUiClick();
            return true;
        }

        private void HandleWeaponActions(float dt)
        {
            // Weapon switching (1/2/3/4) — cancels active reload cleanly!
            if (Input.GetKeyDown(KeyCode.Alpha1)) EquipWeapon("rifle");
            else if (Input.GetKeyDown(KeyCode.Alpha2)) EquipWeapon("smg");
            else if (Input.GetKeyDown(KeyCode.Alpha3)) EquipWeapon("sniper");
            else if (Input.GetKeyDown(KeyCode.Alpha4)) EquipWeapon("shotgun");

            float scroll = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(scroll) > 0.05f)
            {
                int idx = Array.IndexOf(WeaponConfigRepository.OrderedIds, _state.ActiveWeaponId.Value);
                if (idx < 0) idx = 0;
                int nextIdx = (idx + (scroll > 0f ? 1 : -1) + WeaponConfigRepository.OrderedIds.Length) % WeaponConfigRepository.OrderedIds.Length;
                EquipWeapon(WeaponConfigRepository.OrderedIds[nextIdx]);
            }

            if (Input.GetKeyDown(KeyCode.R) && !_state.IsReloading.Value)
                TryStartReload();

            if (!_combatEnabled || _currentWeapon == null) return;

            _fireCooldown -= dt;
            if (Input.GetMouseButton(0) && _fireCooldown <= 0f && !_state.IsReloading.Value)
            {
                if (_state.Ammo.Value > 0)
                    FirePlayerWeapon();
                else
                    TryStartReload();
            }
        }

        private void FirePlayerWeapon()
        {
            var cfg = _currentWeapon;
            var ammo = _ammoByWeapon[cfg.Id];
            ammo.InMag--;
            _state.Ammo.Value = ammo.InMag;
            _fireCooldown = 1f / Mathf.Max(0.1f, cfg.FireRate);
            _sinceLastShot = 0f;

            // Recoil & spread bloom
            float stanceMult = (_isCrouching ? 0.75f : 1.0f) * (_isAds ? 0.78f : 1.0f);
            float pitchKick = cfg.RecoilKickPitch * stanceMult;
            float yawKick = UnityEngine.Random.Range(-1f, 1f) * cfg.RecoilKickYaw * stanceMult;
            _recoilTarget.y = Mathf.Clamp(_recoilTarget.y + pitchKick, 0f, 14f);
            _recoilTarget.x = Mathf.Clamp(_recoilTarget.x + yawKick, -8f, 8f);
            _spreadBloom = Mathf.Min(_spreadBloom + (cfg.Id == "shotgun" ? 1.8f : 0.45f), 4.5f);

            if (_viewmodelRig != null)
                _viewmodelRig.KickRecoil(pitchKick, Mathf.Abs(yawKick) + 0.35f);

            Vector3 camOrigin = _fpsCamera.transform.position;
            Vector3 muzzleOrigin = _viewmodelRig != null ? _viewmodelRig.MuzzleWorldPosition : camOrigin + _fpsCamera.transform.forward * 0.65f;
            float spreadDeg = _state.CrosshairSpread.Value;

            bool anyHit = false;
            bool anyHeadshot = false;
            bool anyKill = false;
            int totalDamageDealt = 0;

            for (int p = 0; p < cfg.PelletCount; p++)
            {
                _state.Career.AccuracyShots++;
                Vector3 rayDir = ComputeSpreadDirection(_fpsCamera.transform.forward, _fpsCamera.transform.right, _fpsCamera.transform.up, spreadDeg);
                Vector3 endPoint = camOrigin + rayDir * cfg.Range;

                int hitCount = Physics.RaycastNonAlloc(camOrigin, rayDir, _rayBuffer, cfg.Range, ~0, QueryTriggerInteraction.Ignore);
                SortHitsByDistance(hitCount);

                for (int h = 0; h < hitCount; h++)
                {
                    var hit = _rayBuffer[h];
                    if (hit.collider == null) continue;
                    if (_playerRig != null && hit.collider.transform.IsChildOf(_playerRig)) continue;

                    endPoint = hit.point;
                    SpawnImpact(hit.point, hit.normal);

                    var hitbox = hit.collider.GetComponent<FpsHitbox>();
                    if (hitbox != null && hitbox.OwnerBot != null)
                    {
                        var bot = hitbox.OwnerBot;
                        if (bot.Hp > 0 && bot.SpawnInvulnTimer <= 0f)
                        {
                            anyHit = true;
                            _state.Career.AccuracyHits++;
                            bool isHead = hitbox.IsHead;
                            if (isHead) anyHeadshot = true;

                            int dmg = Mathf.RoundToInt(cfg.Damage * (isHead ? cfg.HeadshotMultiplier : 1f));
                            totalDamageDealt += dmg;
                            bot.Hp -= dmg;
                            bot.RefreshHealthBar();

                            NotifyBotDamaged(bot);

                            if (bot.Hp <= 0)
                            {
                                anyKill = true;
                                HandleBotKilled(bot, cfg, isHead);
                            }
                        }
                    }
                    break;
                }

                SpawnTracer(muzzleOrigin, endPoint, cfg.TracerColor);
            }

            // Weapon 3D gunshot audio
            var audioOpt = AudioPlayOptions.DefaultSfx;
            audioOpt.PitchVariance = 0.06f;
            audioOpt.Volume = 0.85f;
            _audio.PlayAtPosition(cfg.SfxId, muzzleOrigin, audioOpt);

            // Hit confirm event + Hitmarker / Headshot audio
            if (anyHit)
            {
                _bus.Publish(new FpsHitConfirmEvent(totalDamageDealt, anyHeadshot, anyKill));
                string hitSfx = anyHeadshot ? "sfx_fps_headshot" : "sfx_fps_hitmarker";
                var hitOpt = AudioPlayOptions.DefaultUi;
                hitOpt.Volume = anyHeadshot ? 0.95f : 0.72f;
                hitOpt.PitchVariance = 0.04f;
                _audio.Play(hitSfx, hitOpt);
            }

            if (ammo.InMag <= 0 && ammo.Reserve > 0)
                TryStartReload();
        }

        private void TryStartReload()
        {
            if (_currentWeapon == null || _state.IsReloading.Value) return;
            var ammo = _ammoByWeapon[_currentWeapon.Id];
            if (ammo.InMag >= _currentWeapon.MagazineSize || ammo.Reserve <= 0) return;

            CancelActiveReload();
            _reloadCts = new CancellationTokenSource();
            ReloadRoutineAsync(_currentWeapon, _reloadCts.Token).Forget();
        }

        private void CancelActiveReload()
        {
            if (_reloadCts != null)
            {
                _reloadCts.Cancel();
                _reloadCts.Dispose();
                _reloadCts = null;
            }
            _state.IsReloading.Value = false;
            _state.ReloadProgress.Value = 0f;
            if (_currentWeapon != null)
                _state.ActiveWeapon.Value = _currentWeapon.DisplayName;
        }

        private async UniTaskVoid ReloadRoutineAsync(WeaponConfig weapon, CancellationToken ct)
        {
            _state.IsReloading.Value = true;
            _state.ReloadProgress.Value = 0f;

            var sfxOpt = AudioPlayOptions.DefaultSfx;
            sfxOpt.Volume = 0.75f;
            _audio.Play("sfx_fps_reload", sfxOpt);

            float elapsed = 0f;
            float duration = Mathf.Max(0.25f, weapon.ReloadSeconds);
            try
            {
                while (elapsed < duration)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!_time.IsPaused)
                    {
                        elapsed += _time.DeltaTime;
                        _state.ReloadProgress.Value = Mathf.Clamp01(elapsed / duration);
                    }
                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
                }

                if (_currentWeapon == weapon && _ammoByWeapon.TryGetValue(weapon.Id, out var ammo))
                {
                    int needed = weapon.MagazineSize - ammo.InMag;
                    int transfer = Mathf.Min(needed, ammo.Reserve);
                    ammo.InMag += transfer;
                    ammo.Reserve -= transfer;
                    _state.Ammo.Value = ammo.InMag;
                    _state.ReserveAmmo.Value = ammo.Reserve;
                }
            }
            catch (OperationCanceledException)
            {
                // Clean reload cancel on weapon switch or dispose
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    _state.IsReloading.Value = false;
                    _state.ReloadProgress.Value = 0f;
                }
            }
        }

        private void ResetAllWeaponAmmo()
        {
            foreach (var cfg in _weapons.GetAll())
            {
                _ammoByWeapon[cfg.Id] = new WeaponAmmoState
                {
                    InMag = cfg.MagazineSize,
                    Reserve = cfg.ReserveAmmo
                };
            }
        }
    }
}
