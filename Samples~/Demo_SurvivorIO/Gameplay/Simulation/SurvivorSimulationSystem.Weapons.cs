using System.Collections.Generic;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public sealed partial class SurvivorSimulationSystem
    {
        // ===========================
        // WEAPON 1: AUTO-AIM KUNAI (Lv 1..5 + Evo)
        // ===========================
        private void UpdateAutoKunai(float dt)
        {
            _kunaiTimer -= dt;
            if (_kunaiTimer > 0f || _enemies.Count == 0 || _bulletPrefab == null) return;

            int kunaiLv = Mathf.Max(1, _state.GetWeaponLevel(UpgradeConfigRepository.WeaponKunai));
            float range = kunaiLv >= 6 ? 20f : 15f + kunaiLv * 0.7f;
            var nearest = FindNearestEnemy(_player.position, range);
            if (nearest == null) return;

            _kunaiTimer = (1f / Mathf.Max(0.4f, _state.FireRate)) * (HordeMultiplier > 1 ? 0.45f : 1f);
            Vector3 baseDir = nearest.transform.position - _player.position;
            baseDir.y = 0f;
            if (baseDir.sqrMagnitude < 0.001f) baseDir = Vector3.forward;
            baseDir.Normalize();

            int mult = Mathf.Max(1, HordeMultiplier);
            int count = _state.ProjectileCount * mult;
            int pierce = kunaiLv >= 6 ? 2 : (kunaiLv >= 4 ? 1 : 0);
            float spreadAngle = count >= 12 ? (360f / count) : (kunaiLv >= 6 ? 7f : 11f);
            float startAngle = count >= 12 ? 0f : -spreadAngle * (count - 1) * 0.5f;
            int bulletPoolMax = 160 * mult;
            int baseBulletDmg = _state.BulletDamage * mult;

            for (int i = 0; i < count; i++)
            {
                Vector3 dir = Quaternion.Euler(0f, startAngle + i * spreadAngle, 0f) * baseDir;
                var b = _pool.Spawn(_bulletPrefab, _player.position + Vector3.up * 0.55f, Quaternion.LookRotation(dir), null, GroupBullets, bulletPoolMax, PoolLimitMode.RecycleOldest);
                if (b == null) continue;
                b.Velocity = dir * (kunaiLv >= 6 ? 30f : 24f);
                b.Life = 1.4f;
                bool crit = UnityEngine.Random.value < (kunaiLv >= 6 ? 0.24f : 0.10f);
                b.IsCrit = crit;
                b.Damage = Mathf.RoundToInt(baseBulletDmg * (crit ? 1.75f : 1f));
                b.PierceLeft = pierce;
                b.IsFireball = false;
                b.IsEnemyOrb = false;
                _bullets.Add(b);
            }

            _audio.Play("sfx_surv_kunai");
        }

        // ===========================
        // WEAPON 2: ORBITING SAWBLADES (Lv 1..5 + Evo)
        // ===========================
        private void SyncSawbladeCount()
        {
            int lv = _state.GetWeaponLevel(UpgradeConfigRepository.WeaponSawblades);
            int targetCount = lv <= 0 ? 0 : (lv >= 6 ? 6 : Mathf.Min(5, 1 + lv));

            while (_sawblades.Count > targetCount)
            {
                int last = _sawblades.Count - 1;
                var blade = _sawblades[last];
                _sawblades.RemoveAt(last);
                if (blade != null) _pool.Despawn(blade);
            }

            while (_sawblades.Count < targetCount && _sawbladePrefab != null && _player != null)
            {
                var blade = _pool.Spawn(_sawbladePrefab, _player.position, Quaternion.identity, null, GroupSawblades, 8, PoolLimitMode.Expand);
                if (blade == null) break;
                _sawblades.Add(blade);
            }
        }

        private void UpdateOrbitingSawblades(float dt)
        {
            SyncSawbladeCount();
            int count = _sawblades.Count;
            if (count == 0) return;

            int lv = _state.GetWeaponLevel(UpgradeConfigRepository.WeaponSawblades);
            float radius = lv >= 6 ? 4.2f : 2.5f + lv * 0.28f;
            float degPerSec = lv >= 6 ? 410f : 195f + lv * 32f;
            int dmg = Mathf.RoundToInt((18 + lv * 7) * _state.GlobalDamageMultiplier * Mathf.Max(1, HordeMultiplier));

            _sawOrbitAngleDeg = (_sawOrbitAngleDeg + degPerSec * dt) % 360f;
            Vector3 center = _player.position;
            float hitRadius = lv >= 6 ? 1.15f : 0.95f;

            for (int i = 0; i < count; i++)
            {
                var blade = _sawblades[i];
                if (blade == null || !blade.gameObject.activeInHierarchy) continue;

                float angleRad = (_sawOrbitAngleDeg + (360f / count) * i) * Mathf.Deg2Rad;
                Vector3 bladePos = new Vector3(
                    center.x + Mathf.Cos(angleRad) * radius,
                    0.65f,
                    center.z + Mathf.Sin(angleRad) * radius);

                blade.transform.position = bladePos;
                blade.transform.Rotate(0f, 720f * dt, 0f, Space.Self);

                // Query SpatialHashGrid2D around blade
                _grid.PosToCell(bladePos, out int cx, out int cz);
                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int idx = _grid.GetCellHead(cx + dx, cz + dz);
                        while (idx >= 0)
                        {
                            int nextIdx = _grid.GetNext(idx);
                            if (idx < _enemies.Count)
                            {
                                var e = _enemies[idx];
                                if (e != null && e.IsActiveInSim && e.Hp > 0 && e.SawHitCooldown <= 0f)
                                {
                                    float r = hitRadius + e.ContactRadius;
                                    float diffX = e.CachedPos.x - bladePos.x;
                                    float diffZ = e.CachedPos.z - bladePos.z;
                                    if (diffX * diffX + diffZ * diffZ <= r * r)
                                    {
                                        e.SawHitCooldown = 0.34f;
                                        if (!e.IsBoss)
                                        {
                                            Vector3 push = new Vector3(e.CachedPos.x - center.x, 0f, e.CachedPos.z - center.z);
                                            if (push.sqrMagnitude > 0.001f)
                                                e.KnockbackVel = push.normalized * 4.5f;
                                        }
                                        bool crit = UnityEngine.Random.value < 0.12f;
                                        DamageEnemy(e, Mathf.RoundToInt(dmg * (crit ? 1.6f : 1f)), crit, e.CachedPos);
                                    }
                                }
                            }
                            idx = nextIdx;
                        }
                    }
                }
            }
        }

        // ===========================
        // WEAPON 3: CHAIN LIGHTNING (Lv 1..5 + Evo)
        // ===========================
        private void UpdateChainLightning(float dt)
        {
            int lv = _state.GetWeaponLevel(UpgradeConfigRepository.WeaponLightning);
            if (lv <= 0 || _enemies.Count == 0) return;

            _lightningTimer -= dt;
            if (_lightningTimer > 0f) return;

            float cd = lv >= 6 ? 1.05f : Mathf.Max(1.4f, 2.75f - (lv - 1) * 0.28f);
            _lightningTimer = cd;

            int mult = Mathf.Max(1, HordeMultiplier);
            int strikes = (lv >= 6 ? 4 : (lv >= 4 ? 3 : (lv >= 2 ? 2 : 1))) * (mult > 1 ? 4 : 1);
            int chains = lv >= 6 ? 4 : (lv >= 3 ? 3 : 2);
            int baseDmg = Mathf.RoundToInt((42 + lv * 16) * _state.GlobalDamageMultiplier * mult);

            bool anyHit = false;
            _chainVisited.Clear();

            for (int s = 0; s < strikes; s++)
            {
                var target = FindLightningTarget(_player.position, 16.5f, _chainVisited);
                if (target == null) break;

                anyHit = true;
                _chainVisited.Add(target.GenerationId);
                StrikeLightningAt(target, baseDmg, isPrimary: true);

                // Chain jump to nearby enemies
                Vector3 chainOrigin = target.transform.position;
                int chainDmg = Mathf.RoundToInt(baseDmg * 0.78f);
                for (int c = 0; c < chains; c++)
                {
                    var next = FindLightningTarget(chainOrigin, 6.2f, _chainVisited);
                    if (next == null) break;
                    _chainVisited.Add(next.GenerationId);
                    chainOrigin = next.transform.position;
                    StrikeLightningAt(next, chainDmg, isPrimary: false);
                    chainDmg = Mathf.Max(8, Mathf.RoundToInt(chainDmg * 0.85f));
                }
            }

            if (anyHit)
            {
                _audio.Play("sfx_surv_lightning");
                AddTrauma(0.10f);
            }
        }

        private void StrikeLightningAt(SurvivorEnemyVisual target, int dmg, bool isPrimary)
        {
            Vector3 pos = target.transform.position;
            SpawnLightningBeamVfx(pos, isPrimary ? 1.0f : 0.72f);

            bool crit = UnityEngine.Random.value < 0.16f;
            DamageEnemy(target, Mathf.RoundToInt(dmg * (crit ? 1.75f : 1f)), crit, pos);

            // Small AoE zap around strike
            float zapRadius = isPrimary ? 2.0f : 1.3f;
            int zapDmg = Mathf.Max(6, Mathf.RoundToInt(dmg * 0.45f));
            DamageEnemiesInRadius(pos, zapRadius, zapDmg, excludeGen: target.GenerationId);
        }

        private SurvivorEnemyVisual FindLightningTarget(Vector3 origin, float maxRange, HashSet<uint> exclude)
        {
            SurvivorEnemyVisual best = null;
            float bestSqr = maxRange * maxRange;
            // Use SpatialHashGrid2D for short chain jumps (< 8m), stride scan for wide initial strike
            if (maxRange <= 8f)
            {
                int span = Mathf.CeilToInt(maxRange / _grid.CellSize);
                _grid.PosToCell(origin, out int cx, out int cz);
                for (int dz = -span; dz <= span; dz++)
                {
                    for (int dx = -span; dx <= span; dx++)
                    {
                        int idx = _grid.GetCellHead(cx + dx, cz + dz);
                        while (idx >= 0)
                        {
                            if (idx < _enemies.Count)
                            {
                                var e = _enemies[idx];
                                if (e != null && e.IsActiveInSim && e.Hp > 0 && !exclude.Contains(e.GenerationId))
                                {
                                    float dX = e.CachedPos.x - origin.x;
                                    float dZ = e.CachedPos.z - origin.z;
                                    float sqr = dX * dX + dZ * dZ;
                                    if (sqr < bestSqr) { bestSqr = sqr; best = e; }
                                }
                            }
                            idx = _grid.GetNext(idx);
                        }
                    }
                }
                return best;
            }

            int step = _enemies.Count > 120 ? Mathf.Max(1, _enemies.Count / 80) : 1;
            for (int i = 0; i < _enemies.Count; i += step)
            {
                var e = _enemies[i];
                if (e == null || !e.IsActiveInSim || e.Hp <= 0) continue;
                if (exclude.Contains(e.GenerationId)) continue;
                float dX = e.CachedPos.x - origin.x;
                float dZ = e.CachedPos.z - origin.z;
                float sqr = dX * dX + dZ * dZ;
                if (sqr < bestSqr)
                {
                    bestSqr = sqr;
                    best = e;
                }
            }
            return best;
        }

        // ===========================
        // WEAPON 4: EXPLOSIVE FIREBALL (Lv 1..5 + Evo)
        // ===========================
        private void UpdateExplosiveFireball(float dt)
        {
            int lv = _state.GetWeaponLevel(UpgradeConfigRepository.WeaponFireball);
            if (lv <= 0 || _enemies.Count == 0 || _fireballPrefab == null) return;

            _fireballTimer -= dt;
            if (_fireballTimer > 0f) return;

            _fireballTimer = lv >= 6 ? 1.55f : Mathf.Max(1.9f, 3.0f - (lv - 1) * 0.24f);

            // Aim at densest enemy cluster within 17m
            var clusterTarget = FindDensestClusterEnemy(_player.position, 17f);
            if (clusterTarget == null) return;

            Vector3 baseDir = clusterTarget.transform.position - _player.position;
            baseDir.y = 0f;
            if (baseDir.sqrMagnitude < 0.001f) baseDir = Vector3.forward;
            baseDir.Normalize();

            int mult = Mathf.Max(1, HordeMultiplier);
            int count = (lv >= 6 ? 3 : (lv >= 5 ? 3 : (lv >= 3 ? 2 : 1))) * mult;
            float blastRadius = lv >= 6 ? 4.8f : 2.6f + lv * 0.35f;
            int dmg = Mathf.RoundToInt((46 + lv * 18) * _state.GlobalDamageMultiplier * mult);
            float spread = count >= 8 ? (360f / count) : 18f;
            float start = count >= 8 ? 0f : -spread * (count - 1) * 0.5f;

            for (int i = 0; i < count; i++)
            {
                Vector3 dir = Quaternion.Euler(0f, start + i * spread, 0f) * baseDir;
                var fb = _pool.Spawn(_fireballPrefab, _player.position + Vector3.up * 0.7f, Quaternion.LookRotation(dir), null, GroupBullets, 24 * mult, PoolLimitMode.RecycleOldest);
                if (fb == null) continue;
                fb.Velocity = dir * 13.5f;
                fb.Life = 1.15f;
                fb.Damage = dmg;
                fb.IsCrit = false;
                fb.PierceLeft = 0;
                fb.IsFireball = true;
                fb.BlastRadius = blastRadius;
                fb.IsEnemyOrb = false;
                _bullets.Add(fb);
            }
        }

        private SurvivorEnemyVisual FindDensestClusterEnemy(Vector3 origin, float maxRange)
        {
            SurvivorEnemyVisual best = null;
            int bestNeighbors = -1;
            float maxSqr = maxRange * maxRange;

            int step = _enemies.Count > 45 ? Mathf.Max(2, _enemies.Count / 40) : 1;
            for (int i = 0; i < _enemies.Count; i += step)
            {
                var e = _enemies[i];
                if (e == null || !e.IsActiveInSim || e.Hp <= 0) continue;
                Vector3 ePos = e.CachedPos;
                float dX = ePos.x - origin.x;
                float dZ = ePos.z - origin.z;
                if (dX * dX + dZ * dZ > maxSqr) continue;

                _grid.PosToCell(ePos, out int cx, out int cz);
                int count = 0;
                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int idx = _grid.GetCellHead(cx + dx, cz + dz);
                        while (idx >= 0)
                        {
                            count++;
                            idx = _grid.GetNext(idx);
                        }
                    }
                }

                if (e.IsBoss) count += 4;
                if (count > bestNeighbors)
                {
                    bestNeighbors = count;
                    best = e;
                }
            }

            return best ?? FindNearestEnemy(origin, maxRange);
        }

        private void DetonateFireball(Vector3 pos, float radius, int damage)
        {
            SpawnExpandingRingVfx(pos, radius, 0.34f, new Color(1.0f, 0.42f, 0.10f));
            DamageEnemiesInRadius(pos, radius, damage, excludeGen: 0);
            AddTrauma(0.16f);
            _audio.PlayAtPosition("sfx_surv_fireball", pos);
        }

        // ===========================
        // PROJECTILES (Player Kunai + Fireball)
        // ===========================
        private void UpdateBullets(float dt)
        {
            for (int i = _bullets.Count - 1; i >= 0; i--)
            {
                var b = _bullets[i];
                if (b == null || !b.IsActiveInSim) { _bullets.RemoveAt(i); continue; }

                b.Life -= dt;
                Vector3 pos = b.CachedPos + b.Velocity * dt;
                b.SetPositionFast(pos);

                if (b.Life <= 0f)
                {
                    if (b.IsFireball) DetonateFireball(pos, b.BlastRadius, b.Damage);
                    _bullets.RemoveAt(i);
                    _pool.Despawn(b);
                    continue;
                }

                bool consumed = false;
                _grid.PosToCell(pos, out int cx, out int cz);
                for (int dz = -1; dz <= 1 && !consumed; dz++)
                {
                    for (int dx = -1; dx <= 1 && !consumed; dx++)
                    {
                        int idx = _grid.GetCellHead(cx + dx, cz + dz);
                        while (idx >= 0)
                        {
                            int nextIdx = _grid.GetNext(idx);
                            if (idx < _enemies.Count)
                            {
                                var enemy = _enemies[idx];
                                if (enemy != null && enemy.IsActiveInSim && enemy.Hp > 0 && enemy.GenerationId != b.LastHitGeneration)
                                {
                                    float hitRadius = enemy.ContactRadius + (b.IsFireball ? 0.55f : 0.32f);
                                    float dX = enemy.CachedPos.x - pos.x;
                                    float dZ = enemy.CachedPos.z - pos.z;
                                    if (dX * dX + dZ * dZ <= hitRadius * hitRadius)
                                    {
                                        if (b.IsFireball)
                                        {
                                            DetonateFireball(pos, b.BlastRadius, b.Damage);
                                            consumed = true;
                                            break;
                                        }

                                        b.LastHitGeneration = enemy.GenerationId;
                                        DamageEnemy(enemy, b.Damage, b.IsCrit, pos);
                                        if (b.PierceLeft > 0)
                                        {
                                            b.PierceLeft--;
                                        }
                                        else
                                        {
                                            consumed = true;
                                            break;
                                        }
                                    }
                                }
                            }
                            idx = nextIdx;
                        }
                    }
                }

                if (consumed)
                {
                    _bullets.RemoveAt(i);
                    _pool.Despawn(b);
                }
            }
        }
    }
}
