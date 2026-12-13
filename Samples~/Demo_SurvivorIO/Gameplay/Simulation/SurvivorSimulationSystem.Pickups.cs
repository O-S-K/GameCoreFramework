using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public sealed partial class SurvivorSimulationSystem
    {
        // ===========================
        // XP GEMS + GEM MERGING + FIELD PICKUPS
        // ===========================
        private void SpawnXpGem(Vector3 pos, int xpValue, int tier)
        {
            if (_gemPrefab == null) return;

            // Gem Merging to protect XP before RecycleOldest cap
            if (_gems.Count >= 420)
                MergeDistantSmallGems();

            Vector3 spawnPos = new Vector3(pos.x, 0.45f, pos.z);
            var gem = _pool.Spawn(_gemPrefab, spawnPos, Quaternion.Euler(45f, 45f, 0f), null, GroupGems, 500, PoolLimitMode.RecycleOldest);
            if (gem == null) return;

            gem.Value = xpValue;
            gem.Tier = tier;
            gem.IsMagnetized = false;
            gem.MagnetSpeed = 14f;
            gem.CachedPos = spawnPos;
            gem.SetJobBobActive(true, new Vector3(pos.x, 0.42f, pos.z));

            if (tier >= 2)
            {
                gem.SetScaleFast(Vector3.one * 0.72f);
                gem.SetTint(ColorGemBoss);
            }
            else if (tier == 1)
            {
                gem.SetScaleFast(Vector3.one * 0.54f);
                gem.SetTint(ColorGemMed);
            }
            else
            {
                gem.SetScaleFast(Vector3.one * 0.40f);
                gem.SetTint(ColorGemSmall);
            }

            _gems.Add(gem);
        }

        private void MergeDistantSmallGems()
        {
            int mergedXp = 0;
            int mergedCount = 0;
            Vector3 mergePos = Vector3.zero;
            Vector3 playerPos = _player.position;

            for (int i = _gems.Count - 1; i >= 0 && mergedCount < 10; i--)
            {
                var g = _gems[i];
                if (g == null || !g.IsActiveInSim || g.Tier != 0 || g.IsMagnetized) continue;
                float dX = g.CachedPos.x - playerPos.x;
                float dZ = g.CachedPos.z - playerPos.z;
                if (dX * dX + dZ * dZ < 14f * 14f) continue;

                mergePos = g.CachedPos;
                mergedXp += g.Value;
                mergedCount++;
                _gems.RemoveAt(i);
                _pool.Despawn(g);
            }

            if (mergedCount > 0 && mergedXp > 0)
            {
                var big = _pool.Spawn(_gemPrefab, mergePos, Quaternion.Euler(45f, 45f, 0f), null, GroupGems, 500, PoolLimitMode.RecycleOldest);
                if (big != null)
                {
                    big.Value = mergedXp;
                    big.Tier = 2;
                    big.CachedPos = mergePos;
                    big.SetScaleFast(Vector3.one * 0.72f);
                    big.SetTint(ColorGemBoss);
                    big.SetJobBobActive(true, new Vector3(mergePos.x, 0.42f, mergePos.z));
                    _gems.Add(big);
                }
            }
        }

        private void SpawnFieldPickup(Vector3 pos, FieldPickupType type)
        {
            if (_pickupPrefab == null) return;
            var p = _pool.Spawn(_pickupPrefab, new Vector3(pos.x, 0.65f, pos.z), Quaternion.identity, null, GroupPickups, 20, PoolLimitMode.RecycleOldest);
            if (p == null) return;

            p.PickupType = type;
            p.Value = type == FieldPickupType.GoldCoin ? 25 : 1;
            p.transform.localScale = type == FieldPickupType.ScreenClearBomb ? Vector3.one * 0.85f : Vector3.one * 0.72f;
            p.SetJobBobActive(true, new Vector3(pos.x, 0.65f, pos.z));

            switch (type)
            {
                case FieldPickupType.MagnetOrb: p.SetTint(ColorPickupMagnet); break;
                case FieldPickupType.Medkit: p.SetTint(ColorPickupMedkit); break;
                case FieldPickupType.ScreenClearBomb: p.SetTint(ColorPickupBomb); break;
                case FieldPickupType.GoldCoin: p.SetTint(ColorPickupGold); break;
            }

            if (!_pickups.Contains(p)) _pickups.Add(p);
        }

        private void UpdateXpGems(float dt)
        {
            Vector3 playerPos = _player.position;
            float pullSqr = _state.PickupRadius * _state.PickupRadius;

            for (int i = _gems.Count - 1; i >= 0; i--)
            {
                var gem = _gems[i];
                if (gem == null || !gem.IsActiveInSim) { _gems.RemoveAt(i); continue; }

                Vector3 pos = gem.CachedPos;
                float dx = playerPos.x - pos.x;
                float dz = playerPos.z - pos.z;
                float sqrDist = dx * dx + dz * dz;

                if (!gem.IsMagnetized && sqrDist < pullSqr)
                {
                    gem.IsMagnetized = true;
                    gem.SetJobBobActive(false, pos);
                }

                if (gem.IsMagnetized)
                {
                    gem.MagnetSpeed = Mathf.Min(34f, gem.MagnetSpeed + 28f * dt);
                    float dist = Mathf.Sqrt(sqrDist);
                    if (dist > 0.001f)
                    {
                        float step = gem.MagnetSpeed * dt / dist;
                        pos.x += dx * step;
                        pos.z += dz * step;
                        gem.SetPositionFast(pos);
                    }
                }
                // Idle bob + spin runs in parallel on worker threads via JobBobAndSpinner!

                if (sqrDist < 0.92f * 0.92f)
                {
                    int val = gem.Value;
                    _gems.RemoveAt(i);
                    _pool.Despawn(gem);
                    GainXp(val);
                    if (_isRunEnded) return;
                }
            }
        }

        private void UpdateFieldPickups(float dt)
        {
            Vector3 playerPos = _player.position;
            for (int i = _pickups.Count - 1; i >= 0; i--)
            {
                var p = _pickups[i];
                if (p == null || !p.gameObject.activeInHierarchy) { _pickups.RemoveAt(i); continue; }

                Vector3 pos = p.transform.position;
                Vector3 toPlayer = playerPos - pos;
                toPlayer.y = 0f;
                float sqrDist = toPlayer.sqrMagnitude;
                if (sqrDist < 3.0f * 3.0f)
                {
                    if (!p.IsBeingPulled)
                    {
                        p.IsBeingPulled = true;
                        p.SetJobBobActive(false, pos);
                    }
                    p.transform.position += toPlayer.normalized * (11f * dt);
                }
                // Idle bob + spin runs in parallel on worker threads via JobBobAndSpinner!

                if (sqrDist < 1.1f * 1.1f)
                {
                    var pType = p.PickupType;
                    int val = p.Value;
                    _pickups.RemoveAt(i);
                    _pool.Despawn(p);
                    ActivateFieldPickup(pType, val);
                }
            }
        }

        private void ActivateFieldPickup(FieldPickupType type, int value)
        {
            switch (type)
            {
                case FieldPickupType.MagnetOrb:
                    // Suck EVERY XP gem across the entire arena straight to Hero!
                    for (int i = 0; i < _gems.Count; i++)
                    {
                        if (_gems[i] != null && _gems[i].IsActiveInSim)
                        {
                            _gems[i].IsMagnetized = true;
                            _gems[i].MagnetSpeed = 24f;
                            _gems[i].SetJobBobActive(false, _gems[i].CachedPos);
                        }
                    }
                    SpawnExpandingRingVfx(_player.position, 8f, 0.4f, ColorPickupMagnet);
                    _audio.Play("sfx_surv_levelup");
                    break;

                case FieldPickupType.Medkit:
                    int heal = Mathf.Max(15, Mathf.RoundToInt(_state.MaxHp.Value * 0.30f));
                    _state.Hp.Value = Mathf.Min(_state.MaxHp.Value, _state.Hp.Value + heal);
                    _bus.Publish(new SurvivorDamageDealtEvent(_player.position + Vector3.up * 1.6f, heal, isCrit: false, isPlayerHit: false, isHeal: true));
                    _audio.Play("sfx_surv_gem");
                    break;

                case FieldPickupType.ScreenClearBomb:
                    // Wipe all non-boss enemies with massive shockwave & damage Boss!
                    SpawnExpandingRingVfx(_player.position, 22f, 0.55f, ColorPickupBomb);
                    AddTrauma(0.85f);
                    _audio.Play("sfx_surv_fireball");
                    for (int i = _enemies.Count - 1; i >= 0; i--)
                    {
                        var e = _enemies[i];
                        if (e == null || !e.IsActiveInSim || e.Hp <= 0) continue;
                        if (e.IsBoss)
                            DamageEnemy(e, Mathf.RoundToInt(e.MaxHp * 0.18f), isCrit: true, e.CachedPos);
                        else
                            DamageEnemy(e, 9999, isCrit: true, e.CachedPos);
                    }
                    break;

                case FieldPickupType.GoldCoin:
                    _state.GoldThisRun.Value += value;
                    _state.MetaSave.TotalGold += value;
                    _state.MetaRevision.Value++;
                    MarkMetaDirty();
                    _audio.Play("sfx_surv_gem");
                    break;
            }
        }

        // ===========================
        // MULTI-LEVEL-UP + PRIORITY POPUP QUEUE + REF-COUNTED PAUSE LOCK
        // ===========================
        private void GainXp(int amount)
        {
            _state.Xp.Value += amount;

            // While loop cleanly handles 1 Boss gem granting 2+ levels simultaneously!
            while (_state.Xp.Value >= _state.XpToNext.Value)
            {
                _state.Xp.Value -= _state.XpToNext.Value;
                _state.Level.Value++;
                _state.XpToNext.Value = SurvivorRunState.ComputeXpRequired(_state.Level.Value);

                _bus.Publish(new SurvivorLevelUpEvent(_state.Level.Value));
                _audio.Play("sfx_surv_levelup");

                // Ref-counted pause lock ensures gameplay stays frozen until ALL queued Level-Up popups resolve!
                _pause.Acquire(PauseReasonLevelUp);

                var choices = DraftUpgrades(null);
                var model = new SurvivorUpgradePopupModel(
                    choices,
                    OnUpgradeChosen,
                    onReroll: HandleUpgradeReroll,
                    state: _state,
                    onCancelledWithoutChoice: () => _pause.Release(PauseReasonLevelUp));

                _ui.EnqueueAsync<SurvivorUpgradePopupView>(model, priority: 100).Forget();
            }
        }

        private List<UpgradeConfig> HandleUpgradeReroll(List<UpgradeConfig> currentChoices)
        {
            if (_state.RerollsLeft.Value <= 0) return currentChoices;
            _state.RerollsLeft.Value--;
            _audio.Play("sfx_ui_click");

            var exclude = new HashSet<string>();
            if (currentChoices != null)
            {
                for (int i = 0; i < currentChoices.Count; i++)
                    exclude.Add(currentChoices[i].Id);
            }
            return DraftUpgrades(exclude);
        }

        private void OnUpgradeChosen(UpgradeConfig chosen)
        {
            _state.ApplyUpgrade(chosen);
            SyncSawbladeCount();
            _audio.Play("sfx_ui_click");
            _pause.Release(PauseReasonLevelUp);
        }

        private List<UpgradeConfig> DraftUpgrades(HashSet<string> excludeIds)
        {
            if (_upgrades is UpgradeConfigRepository repo)
                return repo.DraftChoices(_state, 3, excludeIds);

            var all = new List<UpgradeConfig>(_upgrades.GetAll());
            var result = new List<UpgradeConfig>(3);
            for (int i = 0; i < 3 && all.Count > 0; i++)
            {
                int idx = UnityEngine.Random.Range(0, all.Count);
                result.Add(all[idx]);
                all.RemoveAt(idx);
            }
            return result;
        }
    }
}
