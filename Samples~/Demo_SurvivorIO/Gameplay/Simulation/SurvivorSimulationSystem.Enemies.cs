using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public sealed partial class SurvivorSimulationSystem
    {
        // ===========================
        // WAVES & 4 ENEMY ARCHETYPES
        // ===========================
        private void UpdateWavesAndSpawning(float dt)
        {
            _waveTimer += dt;
            if (_waveTimer >= 22f)
            {
                _waveTimer = 0f;
                int nextWave = _state.Wave.Value + 1;
                _state.Wave.Value = nextWave;
                bool isBoss = nextWave % 2 == 0;
                _bus.Publish(new SurvivorWaveStartedEvent(nextWave, isBoss), sticky: true);

                if (nextWave > _state.MetaSave.HighestWave)
                {
                    _state.MetaSave.HighestWave = nextWave;
                    MarkMetaDirty();
                }

                if (isBoss)
                {
                    SpawnEnemy(EnemyArchetype.Boss);
                    string bossTitle = BossNames[(nextWave / 2 - 1) % BossNames.Length];
                    _audio.Play("sfx_surv_boss");
                    // Priority 50 < Level-Up (100) so Priority Popup Queue orders Level-Up first!
                    _ui.EnqueueAsync<SurvivorBannerPopupView>(
                        new SurvivorBannerModel($"BOSS WAVE {nextWave}: {bossTitle}!", "Watch the RED telegraph ring on the ground and dodge the shockwave slam!"),
                        priority: 50).Forget();
                }
            }

            _spawnTimer -= dt;
            int mult = Mathf.Max(1, HordeMultiplier);
            float baseInterval = Mathf.Max(0.20f, 0.85f - _state.Wave.Value * 0.07f);
            float spawnInterval = mult > 1 ? Mathf.Max(0.16f, baseInterval * 0.45f) : baseInterval;
            if (_spawnTimer <= 0f)
            {
                _spawnTimer = spawnInterval;
                int batch = Mathf.Min(4, 1 + _state.Wave.Value / 2) * mult;
                for (int i = 0; i < batch; i++)
                {
                    EnemyArchetype arch = RollArchetypeForWave(_state.Wave.Value);
                    SpawnEnemy(arch);
                }
            }

            // Periodic special Field Pickup drop (Magnet / Medkit / Screen-Clear Bomb)
            _fieldDropTimer -= dt;
            if (_fieldDropTimer <= 0f)
            {
                _fieldDropTimer = 18f;
                float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                float dist = UnityEngine.Random.Range(7f, 12f);
                Vector3 dropPos = ClampToArena(_player.position + new Vector3(Mathf.Cos(angle) * dist, 0.55f, Mathf.Sin(angle) * dist));
                float r = UnityEngine.Random.value;
                FieldPickupType pType = r < 0.36f
                    ? FieldPickupType.MagnetOrb
                    : (r < 0.72f ? FieldPickupType.Medkit : FieldPickupType.ScreenClearBomb);
                SpawnFieldPickup(dropPos, pType);
            }
        }

        private static EnemyArchetype RollArchetypeForWave(int wave)
        {
            float r = UnityEngine.Random.value;
            if (wave <= 1) return EnemyArchetype.Swarmer;
            if (wave == 2) return r < 0.75f ? EnemyArchetype.Swarmer : EnemyArchetype.Charger;
            if (r < 0.55f) return EnemyArchetype.Swarmer;
            if (r < 0.78f) return EnemyArchetype.Charger;
            return EnemyArchetype.RangedSpitter;
        }

        private void SpawnEnemy(EnemyArchetype archetype)
        {
            if (_enemyPrefab == null) return;

            Vector3 spawnPos = SampleSafeSpawnPosition();
            bool isBoss = archetype == EnemyArchetype.Boss;
            string group = isBoss ? GroupBosses : GroupEnemies;
            int mult = Mathf.Max(1, HordeMultiplier);
            int maxSize = isBoss ? 4 : (125 * mult);
            PoolLimitMode mode = isBoss ? PoolLimitMode.Expand : PoolLimitMode.RecycleOldest;

            var enemy = _pool.Spawn(_enemyPrefab, spawnPos, Quaternion.identity, null, group, maxSize, mode);
            if (enemy == null) return;

            int wave = _state.Wave.Value;
            // Scale enemy HP alongside 10x damage so hundreds of monsters stay alive simultaneously on screen for real stress testing!
            float hpScale = (1f + (wave - 1) * 0.28f) * (mult > 1 ? mult * 1.4f : 1f);

            enemy.Archetype = archetype;
            enemy.IsBoss = isBoss;
            enemy.GenerationId = ++_nextGeneration;

            switch (archetype)
            {
                case EnemyArchetype.Swarmer:
                    enemy.MaxHp = Mathf.RoundToInt(30 * hpScale);
                    enemy.Speed = 3.5f + Mathf.Min(2.2f, wave * 0.14f);
                    enemy.ContactRadius = 0.62f;
                    enemy.ContactDamage = 8 + wave;
                    enemy.XpDropValue = 1;
                    enemy.BaseColor = ColorSwarmer;
                    enemy.transform.localScale = new Vector3(0.92f, 0.92f, 0.92f);
                    break;

                case EnemyArchetype.Charger:
                    enemy.MaxHp = Mathf.RoundToInt(65 * hpScale);
                    enemy.Speed = 3.2f + Mathf.Min(1.5f, wave * 0.10f);
                    enemy.ContactRadius = 0.76f;
                    enemy.ContactDamage = 14 + wave * 2;
                    enemy.XpDropValue = 5;
                    enemy.BaseColor = ColorCharger;
                    enemy.transform.localScale = new Vector3(1.18f, 1.05f, 1.32f);
                    break;

                case EnemyArchetype.RangedSpitter:
                    enemy.MaxHp = Mathf.RoundToInt(52 * hpScale);
                    enemy.Speed = 2.9f;
                    enemy.ContactRadius = 0.68f;
                    enemy.ContactDamage = 10 + wave;
                    enemy.XpDropValue = 5;
                    enemy.ActionCooldown = UnityEngine.Random.Range(1.4f, 2.5f);
                    enemy.BaseColor = ColorSpitter;
                    enemy.transform.localScale = new Vector3(1.02f, 1.25f, 1.02f);
                    break;

                case EnemyArchetype.Boss:
                    enemy.MaxHp = Mathf.RoundToInt((420 + wave * 180) * (1f + wave * 0.12f));
                    enemy.Speed = 3.1f + Mathf.Min(1.2f, wave * 0.08f);
                    enemy.ContactRadius = 1.65f;
                    enemy.ContactDamage = 22 + wave * 2;
                    enemy.XpDropValue = 15;
                    enemy.ActionCooldown = 2.8f;
                    enemy.BaseColor = ColorBoss;
                    enemy.BossTitle = BossNames[(Mathf.Max(1, wave / 2) - 1) % BossNames.Length];
                    enemy.transform.localScale = new Vector3(2.45f, 2.55f, 2.45f);

                    _activeBoss = enemy;
                    _state.BossActive.Value = true;
                    _state.BossName.Value = enemy.BossTitle;
                    _state.BossMaxHp.Value = enemy.MaxHp;
                    _state.BossHp.Value = enemy.MaxHp;
                    _bus.Publish(new SurvivorBossSpawnedEvent(enemy.BossTitle, enemy.MaxHp, wave));
                    break;
            }

            enemy.Hp = enemy.MaxHp;
            enemy.CachedPos = spawnPos;
            enemy.SetTint(enemy.BaseColor);
            _enemies.Add(enemy);
        }

        private Vector3 SampleSafeSpawnPosition()
        {
            float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            float dist = UnityEngine.Random.Range(14.5f, 19.5f);
            Vector3 candidate = _player.position + new Vector3(Mathf.Cos(angle) * dist, 0.55f, Mathf.Sin(angle) * dist);

            if (Mathf.Abs(candidate.x) > ArenaLimit - 1f || Mathf.Abs(candidate.z) > ArenaLimit - 1f)
            {
                Vector3 toCenter = (-_player.position);
                toCenter.y = 0f;
                if (toCenter.sqrMagnitude < 0.1f) toCenter = Vector3.forward;
                toCenter.Normalize();
                Vector3 perp = new Vector3(-toCenter.z, 0f, toCenter.x);
                candidate = _player.position + (toCenter * 15f) + perp * UnityEngine.Random.Range(-7f, 7f);
            }

            return ClampToArena(candidate);
        }

        private static Vector3 ClampToArena(Vector3 p)
        {
            p.x = Mathf.Clamp(p.x, -ArenaLimit + 1f, ArenaLimit - 1f);
            p.z = Mathf.Clamp(p.z, -ArenaLimit + 1f, ArenaLimit - 1f);
            return p;
        }

        // ===========================
        // ENEMY ORBS
        // ===========================
        private void UpdateEnemyOrbs(float dt)
        {
            Vector3 playerPos = _player.position;
            for (int i = _enemyOrbs.Count - 1; i >= 0; i--)
            {
                var orb = _enemyOrbs[i];
                if (orb == null || !orb.gameObject.activeInHierarchy) { _enemyOrbs.RemoveAt(i); continue; }

                orb.Life -= dt;
                orb.transform.position += orb.Velocity * dt;

                if (orb.Life <= 0f)
                {
                    _enemyOrbs.RemoveAt(i);
                    _pool.Despawn(orb);
                    continue;
                }

                Vector3 diff = playerPos - orb.transform.position;
                diff.y = 0f;
                if (diff.sqrMagnitude <= 0.92f * 0.92f)
                {
                    int dmg = orb.Damage;
                    _enemyOrbs.RemoveAt(i);
                    _pool.Despawn(orb);
                    ApplyDamageToPlayer(dmg, 0.25f);
                    if (_isRunEnded) return;
                }
            }
        }

        private void SpawnEnemyOrb(Vector3 origin, Vector3 dir, float speed, int damage)
        {
            if (_enemyOrbPrefab == null) return;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.001f) dir = Vector3.forward;
            dir.Normalize();

            var orb = _pool.Spawn(_enemyOrbPrefab, origin + Vector3.up * 0.65f, Quaternion.LookRotation(dir), null, GroupEnemyOrbs, 60, PoolLimitMode.RecycleOldest);
            if (orb == null) return;
            orb.Velocity = dir * speed;
            orb.Life = 4.2f;
            orb.Damage = damage;
            orb.IsEnemyOrb = true;
            if (!_enemyOrbs.Contains(orb)) _enemyOrbs.Add(orb);
        }

        // ===========================
        // ENEMY AI + SOFT SPATIAL SEPARATION + BOSS TELEGRAPH SLAM
        // ===========================
        private void UpdateEnemiesAndBosses(float dt)
        {
            Vector3 playerPos = _player.position;

            for (int i = _enemies.Count - 1; i >= 0; i--)
            {
                var e = _enemies[i];
                if (e == null || !e.IsActiveInSim || e.Hp <= 0)
                {
                    _enemies.RemoveAt(i);
                    continue;
                }

                if (e.SawHitCooldown > 0f) e.SawHitCooldown -= dt;
                if (e.HitFlashTimer > 0f)
                {
                    e.HitFlashTimer -= dt;
                    if (e.HitFlashTimer <= 0f)
                        e.SetTint(e.BaseColor);
                }

                Vector3 pos = e.CachedPos;
                float toPx = playerPos.x - pos.x;
                float toPz = playerPos.z - pos.z;
                float sqrDist = toPx * toPx + toPz * toPz;
                float dist = Mathf.Sqrt(sqrDist);
                Vector3 dirToPlayer = dist > 0.001f ? new Vector3(toPx / dist, 0f, toPz / dist) : Vector3.forward;

                // Soft Spatial Separation using SpatialHashGrid2D + CachedPos (0 C++ Transform reads in inner loop!)
                Vector3 sepForce = Vector3.zero;
                if (!e.IsBoss)
                {
                    _grid.PosToCell(pos, out int cx, out int cz);
                    int visited = 0;
                    for (int dz = -1; dz <= 1 && visited < 12; dz++)
                    {
                        for (int dx = -1; dx <= 1 && visited < 12; dx++)
                        {
                            int nIdx = _grid.GetCellHead(cx + dx, cz + dz);
                            while (nIdx >= 0 && visited < 12)
                            {
                                visited++;
                                if (nIdx != i && nIdx < _enemies.Count)
                                {
                                    var other = _enemies[nIdx];
                                    if (other != null && other.Hp > 0)
                                    {
                                        float ax = pos.x - other.CachedPos.x;
                                        float az = pos.z - other.CachedPos.z;
                                        float minR = e.ContactRadius + other.ContactRadius;
                                        float dSqr = ax * ax + az * az;
                                        if (dSqr < minR * minR && dSqr > 0.0001f)
                                        {
                                            float d = Mathf.Sqrt(dSqr);
                                            float push = (minR - d) * 5.2f / d;
                                            sepForce.x += ax * push;
                                            sepForce.z += az * push;
                                        }
                                    }
                                }
                                nIdx = _grid.GetNext(nIdx);
                            }
                        }
                    }
                }

                Vector3 velocity = Vector3.zero;

                switch (e.Archetype)
                {
                    case EnemyArchetype.Swarmer:
                        velocity = dirToPlayer * e.Speed + sepForce;
                        break;

                    case EnemyArchetype.Charger:
                        e.ActionCooldown -= dt;
                        if (e.AiState == 0) // Chase
                        {
                            velocity = dirToPlayer * e.Speed + sepForce;
                            if (dist <= 7.8f && e.ActionCooldown <= 0f)
                            {
                                e.AiState = 1; // Windup
                                e.StateTimer = 0.52f;
                                e.ChargeDir = dirToPlayer;
                                e.SetTint(ColorChargerWindup);
                            }
                        }
                        else if (e.AiState == 1) // Pause & Telegraph Windup
                        {
                            e.StateTimer -= dt;
                            velocity = sepForce * 0.25f;
                            if (e.StateTimer <= 0f)
                            {
                                e.AiState = 2; // Dash!
                                e.StateTimer = 0.45f;
                                e.SetTint(e.BaseColor);
                            }
                        }
                        else // Dash
                        {
                            e.StateTimer -= dt;
                            velocity = e.ChargeDir * 11.8f;
                            if (e.StateTimer <= 0f)
                            {
                                e.AiState = 0;
                                e.ActionCooldown = 2.2f;
                            }
                        }
                        break;

                    case EnemyArchetype.RangedSpitter:
                        e.ActionCooldown -= dt;
                        if (dist > 11.0f) velocity = dirToPlayer * e.Speed + sepForce;
                        else if (dist < 6.8f) velocity = -dirToPlayer * (e.Speed * 0.7f) + sepForce;
                        else velocity = new Vector3(-dirToPlayer.z, 0f, dirToPlayer.x) * (e.Speed * 0.45f) + sepForce;

                        if (e.ActionCooldown <= 0f && dist <= 16f)
                        {
                            e.ActionCooldown = 2.55f;
                            SpawnEnemyOrb(pos, dirToPlayer, 7.6f, 12 + _state.Wave.Value);
                        }
                        break;

                    case EnemyArchetype.Boss:
                        UpdateBossAi(e, dt, dist, dirToPlayer, out velocity);
                        break;
                }

                // Apply knockback decay
                if (e.KnockbackVel.sqrMagnitude > 0.01f)
                {
                    velocity += e.KnockbackVel;
                    e.KnockbackVel = Vector3.Lerp(e.KnockbackVel, Vector3.zero, Mathf.Min(1f, 10f * dt));
                }

                Vector3 nextPos = ClampToArena(pos + velocity * dt);
                nextPos.y = e.IsBoss ? 1.25f : 0.55f;
                e.CachedPos = nextPos;

                // Combine position + rotation into 1 C++ SetPositionAndRotation call (and stagger rotation Slerp on horde!)
                float velHorizSqr = velocity.x * velocity.x + velocity.z * velocity.z;
                if (velHorizSqr > 0.05f && (e.IsBoss || ((i + _tickFrame) & 1) == 0))
                {
                    Quaternion targetRot = Quaternion.LookRotation(new Vector3(velocity.x, 0f, velocity.z));
                    e.CachedRot = Quaternion.Slerp(e.CachedRot, targetRot, Mathf.Min(1f, 16f * dt));
                    e.CachedTransform.SetPositionAndRotation(nextPos, e.CachedRot);
                }
                else
                {
                    e.CachedTransform.position = nextPos;
                }

                // Contact Damage Check
                float touchDist = e.ContactRadius + 0.48f;
                if (sqrDist <= touchDist * touchDist && _damageInvulnTimer <= 0f)
                {
                    ApplyDamageToPlayer(e.ContactDamage, 0.35f);
                    if (_isRunEnded) return;
                }
            }
        }

        private void UpdateBossAi(SurvivorEnemyVisual boss, float dt, float dist, Vector3 dirToPlayer, out Vector3 velocity)
        {
            const float slamRadius = 4.8f;
            const float windupDuration = 1.15f;

            boss.ActionCooldown -= dt;
            if (boss.AiState == 0) // Chase
            {
                velocity = dirToPlayer * boss.Speed;
                if (boss.ActionCooldown <= 0f && dist <= 11.5f)
                {
                    boss.AiState = 1; // Slam Telegraph Windup!
                    boss.StateTimer = windupDuration;
                    boss.ChargeDir = _player.position; // store slam center

                    if (_bossTelegraphPrefab != null)
                    {
                        Vector3 ringPos = new Vector3(boss.ChargeDir.x, 0.06f, boss.ChargeDir.z);
                        var ring = _pool.Spawn(_bossTelegraphPrefab, ringPos, Quaternion.identity, null, GroupTelegraphs, 4, PoolLimitMode.Expand);
                        if (ring != null)
                        {
                            ring.SetProgress(slamRadius, 0f);
                            boss.ActiveTelegraph = ring;
                        }
                    }
                }
            }
            else if (boss.AiState == 1) // Expanding Red Telegraph Ring on Ground!
            {
                velocity = (boss.ChargeDir - boss.transform.position);
                velocity.y = 0f;
                if (velocity.sqrMagnitude > 0.4f) velocity = velocity.normalized * (boss.Speed * 0.45f);
                else velocity = Vector3.zero;

                boss.StateTimer -= dt;
                float progress = 1f - Mathf.Clamp01(boss.StateTimer / windupDuration);
                if (boss.ActiveTelegraph != null)
                    boss.ActiveTelegraph.SetProgress(slamRadius, progress);

                if (boss.StateTimer <= 0f)
                {
                    // SLAM IMPACT!
                    Vector3 slamCenter = boss.ChargeDir;
                    if (boss.ActiveTelegraph != null)
                    {
                        _pool.Despawn(boss.ActiveTelegraph);
                        boss.ActiveTelegraph = null;
                    }

                    SpawnExpandingRingVfx(slamCenter, slamRadius, 0.45f, new Color(1f, 0.14f, 0.22f));
                    AddTrauma(0.65f);
                    _audio.PlayAtPosition("sfx_surv_boss", slamCenter);

                    Vector3 toHero = _player.position - slamCenter;
                    toHero.y = 0f;
                    if (toHero.sqrMagnitude <= slamRadius * slamRadius)
                    {
                        ApplyDamageToPlayer(boss.ContactDamage + 12, 0.6f, ignoreIFrames: true);
                    }

                    // Radial barrage of 8 slow purple orbs
                    int orbCount = boss.Hp < boss.MaxHp * 0.45f ? 12 : 8;
                    for (int k = 0; k < orbCount; k++)
                    {
                        float a = (360f / orbCount) * k * Mathf.Deg2Rad;
                        SpawnEnemyOrb(boss.transform.position, new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)), 6.8f, 14 + _state.Wave.Value);
                    }

                    boss.AiState = 0;
                    boss.ActionCooldown = boss.Hp < boss.MaxHp * 0.45f ? 3.2f : 4.4f;
                }
            }
            else
            {
                velocity = dirToPlayer * boss.Speed;
                boss.AiState = 0;
            }
        }

        // ===========================
        // DAMAGE & KILL HANDLING
        // ===========================
        private void DamageEnemy(SurvivorEnemyVisual enemy, int damage, bool isCrit, Vector3 hitPos)
        {
            if (enemy == null || enemy.Hp <= 0) return;

            int actual = Mathf.Max(1, damage);
            enemy.Hp -= actual;
            enemy.HitFlashTimer = 0.08f;
            enemy.SetTint(ColorHitFlash);

            if (enemy.IsBoss && enemy == _activeBoss)
                _state.BossHp.Value = Mathf.Max(0, enemy.Hp);

            if (_dmgEventsThisFrame < 18)
            {
                _dmgEventsThisFrame++;
                _bus.Publish(new SurvivorDamageDealtEvent(hitPos + Vector3.up * 0.9f, actual, isCrit, isPlayerHit: false, isHeal: false));
            }
            SpawnHitBurstVfx(hitPos);

            if (enemy.Hp <= 0)
                KillEnemy(enemy);
        }

        private void DamageEnemiesInRadius(Vector3 center, float radius, int damage, uint excludeGen)
        {
            // SpatialHashGrid2D local cell query instead of O(N) scan across 1,250 enemies!
            int cellSpan = Mathf.Max(1, Mathf.CeilToInt((radius + 1.8f) / _grid.CellSize));
            _grid.PosToCell(center, out int cx, out int cz);

            for (int dz = -cellSpan; dz <= cellSpan; dz++)
            {
                for (int dx = -cellSpan; dx <= cellSpan; dx++)
                {
                    int idx = _grid.GetCellHead(cx + dx, cz + dz);
                    while (idx >= 0)
                    {
                        int nextIdx = _grid.GetNext(idx);
                        if (idx < _enemies.Count)
                        {
                            var e = _enemies[idx];
                            if (e != null && e.IsActiveInSim && e.Hp > 0 && (excludeGen == 0 || e.GenerationId != excludeGen))
                            {
                                float dxPos = e.CachedPos.x - center.x;
                                float dzPos = e.CachedPos.z - center.z;
                                float r = radius + e.ContactRadius;
                                if (dxPos * dxPos + dzPos * dzPos <= r * r)
                                {
                                    bool crit = UnityEngine.Random.value < 0.14f;
                                    DamageEnemy(e, Mathf.RoundToInt(damage * (crit ? 1.6f : 1f)), crit, e.CachedPos);
                                }
                            }
                        }
                        idx = nextIdx;
                    }
                }
            }
        }

        private void KillEnemy(SurvivorEnemyVisual enemy)
        {
            Vector3 pos = enemy.CachedPos;
            bool isBoss = enemy.IsBoss;
            int xpValue = enemy.XpDropValue;

            if (enemy.ActiveTelegraph != null)
            {
                _pool.Despawn(enemy.ActiveTelegraph);
                enemy.ActiveTelegraph = null;
            }

            if (enemy == _activeBoss)
            {
                _activeBoss = null;
                _state.BossActive.Value = false;
                _state.BossHp.Value = 0;
            }

            _enemies.Remove(enemy);
            _pool.Despawn(enemy);

            // Drop XP Gem (Green=1, Blue=5, Gold Boss=15)
            int tier = isBoss ? 2 : (xpValue >= 5 ? 1 : 0);
            SpawnXpGem(pos, xpValue, tier);

            // Boss drops bonus Magnet Orb + Gold!
            if (isBoss)
            {
                SpawnXpGem(pos + new Vector3(1.1f, 0f, 0.4f), 15, 2);
                SpawnFieldPickup(pos + new Vector3(-1.1f, 0f, -0.4f), FieldPickupType.MagnetOrb);
            }
            else
            {
                float dropRoll = UnityEngine.Random.value;
                if (dropRoll < 0.018f) SpawnFieldPickup(pos, FieldPickupType.MagnetOrb);
                else if (dropRoll < 0.036f) SpawnFieldPickup(pos, FieldPickupType.Medkit);
                else if (dropRoll < 0.048f) SpawnFieldPickup(pos, FieldPickupType.ScreenClearBomb);
            }

            _state.Kills.Value++;
            int goldGain = isBoss ? 40 : (xpValue >= 5 ? 4 : 2);
            _state.GoldThisRun.Value += goldGain;
            _state.MetaSave.TotalGold += goldGain;
            if (_state.Kills.Value > _state.MetaSave.BestKills)
                _state.MetaSave.BestKills = _state.Kills.Value;

            _state.MetaRevision.Value++;
            MarkMetaDirty();
            if (_gemSfxCooldown <= 0f)
            {
                _gemSfxCooldown = 0.06f;
                _audio.Play("sfx_surv_gem");
            }
        }
    }
}
