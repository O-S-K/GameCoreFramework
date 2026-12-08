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
            if (_gems.Count >= 155)
                MergeDistantSmallGems();

            var gem = _pool.Spawn(_gemPrefab, new Vector3(pos.x, 0.45f, pos.z), Quaternion.Euler(45f, 45f, 0f), null, GroupGems, 180, PoolLimitMode.RecycleOldest);
            if (gem == null) return;

            gem.Value = xpValue;
            gem.Tier = tier;
            gem.IsMagnetized = false;
            gem.MagnetSpeed = 14f;

            if (tier >= 2)
            {
                gem.transform.localScale = Vector3.one * 0.72f;
                gem.SetTint(ColorGemBoss);
            }
            else if (tier == 1)
            {
                gem.transform.localScale = Vector3.one * 0.54f;
                gem.SetTint(ColorGemMed);
            }
            else
            {
                gem.transform.localScale = Vector3.one * 0.40f;
                gem.SetTint(ColorGemSmall);
            }

            if (!_gems.Contains(gem)) _gems.Add(gem);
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
                if (g == null || !g.gameObject.activeInHierarchy || g.Tier != 0 || g.IsMagnetized) continue;
                if ((g.transform.position - playerPos).sqrMagnitude < 14f * 14f) continue;

                mergePos = g.transform.position;
                mergedXp += g.Value;
                mergedCount++;
                _gems.RemoveAt(i);
                _pool.Despawn(g);
            }

            if (mergedCount > 0 && mergedXp > 0)
            {
                var big = _pool.Spawn(_gemPrefab, mergePos, Quaternion.Euler(45f, 45f, 0f), null, GroupGems, 180, PoolLimitMode.RecycleOldest);
                if (big != null)
                {
                    big.Value = mergedXp;
                    big.Tier = 2;
                    big.transform.localScale = Vector3.one * 0.72f;
                    big.SetTint(ColorGemBoss);
                    if (!_gems.Contains(big)) _gems.Add(big);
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
                if (gem == null || !gem.gameObject.activeInHierarchy) { _gems.RemoveAt(i); continue; }

                Vector3 pos = gem.transform.position;
                Vector3 toPlayer = playerPos - pos;
                toPlayer.y = 0f;
                float sqrDist = toPlayer.sqrMagnitude;

                if (!gem.IsMagnetized && sqrDist < pullSqr)
                    gem.IsMagnetized = true;

                if (gem.IsMagnetized)
                {
                    gem.MagnetSpeed = Mathf.Min(34f, gem.MagnetSpeed + 28f * dt);
                    float dist = Mathf.Sqrt(sqrDist);
                    if (dist > 0.001f)
                        gem.transform.position = pos + (toPlayer / dist) * (gem.MagnetSpeed * dt);
                }
                else
                {
                    gem.BobPhase += dt * 3.5f;
                    gem.transform.position = new Vector3(pos.x, 0.42f + Mathf.Sin(gem.BobPhase) * 0.12f, pos.z);
                    gem.transform.Rotate(0f, 90f * dt, 0f, Space.World);
                }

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

                p.BobPhase += dt * 4f;
                Vector3 pos = p.transform.position;
                p.transform.position = new Vector3(pos.x, 0.65f + Mathf.Sin(p.BobPhase) * 0.16f, pos.z);
                p.transform.Rotate(0f, 120f * dt, 0f, Space.World);

                Vector3 toPlayer = playerPos - pos;
                toPlayer.y = 0f;
                float sqrDist = toPlayer.sqrMagnitude;
                if (sqrDist < 3.0f * 3.0f)
                    p.transform.position += toPlayer.normalized * (11f * dt);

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
                        if (_gems[i] != null && _gems[i].gameObject.activeInHierarchy)
                        {
                            _gems[i].IsMagnetized = true;
                            _gems[i].MagnetSpeed = 24f;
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
                        if (e == null || !e.gameObject.activeInHierarchy || e.Hp <= 0) continue;
                        if (e.IsBoss)
                            DamageEnemy(e, Mathf.RoundToInt(e.MaxHp * 0.18f), isCrit: true, e.transform.position);
                        else
                            DamageEnemy(e, 9999, isCrit: true, e.transform.position);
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
                    state: _state);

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
