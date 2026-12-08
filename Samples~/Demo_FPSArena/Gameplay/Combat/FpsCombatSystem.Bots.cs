using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    public enum FpsBotState : byte
    {
        Patrol = 0,
        Engage = 1,
        Strafe = 2,
        TakeCover = 3,
        Reload = 4,
        Respawn = 5
    }

    internal sealed class FpsBotBrain
    {
        public FpsBotVisual Visual;
        public FpsBotState State = FpsBotState.Patrol;
        public float StateTimer;
        public float ReactionTimer;
        public float FireCooldown;
        public float StrafeDir = 1f;
        public float StrafeTimer;
        public float ReloadTimer;
        public float RespawnTimer;
        public float LosCooldown;
        public bool HasLineOfSight;
        public Vector3 MoveTarget;
        public Vector3 LastKnownPlayerPos;
        public bool HasLastKnownPos;
        public float MemoryTimer;
        public float StuckCheckTimer;
        public Vector3 LastCheckPos;
        public int StuckCount;
        public int Kills;
        public int Deaths;
        public int Score;
    }

    public sealed partial class FpsCombatSystem
    {
        // ===========================
        // TACTICAL AI BOT ENGINE (0 Update() on Bots!)
        // ===========================
        private void UpdateBots(float dt)
        {
            Vector3 playerEye = _fpsCamera != null ? _fpsCamera.transform.position : _playerRig.position + Vector3.up * 1.5f;

            for (int i = 0; i < _botBrains.Count; i++)
            {
                var brain = _botBrains[i];
                var vis = brain.Visual;
                if (vis == null) continue;

                vis.TickVisualEffects(dt, _fpsCamera != null ? _fpsCamera.transform : null);

                // Respawn state
                if (brain.State == FpsBotState.Respawn)
                {
                    brain.RespawnTimer -= dt;
                    if (brain.RespawnTimer <= 0f)
                        RespawnBot(brain);
                    continue;
                }

                // Staggered LOS raycast check against cover walls
                brain.LosCooldown -= dt;
                if (brain.LosCooldown <= 0f)
                {
                    brain.LosCooldown = 0.14f;
                    brain.HasLineOfSight = CheckBotLineOfSight(vis, playerEye);
                    if (brain.HasLineOfSight)
                    {
                        brain.LastKnownPlayerPos = _playerRig.position;
                        brain.HasLastKnownPos = true;
                        brain.MemoryTimer = 4.5f;
                    }
                }

                if (!brain.HasLineOfSight && brain.HasLastKnownPos)
                {
                    brain.MemoryTimer -= dt;
                    if (brain.MemoryTimer <= 0f)
                        brain.HasLastKnownPos = false;
                }

                // Anti-stuck watchdog
                brain.StuckCheckTimer += dt;
                if (brain.StuckCheckTimer >= 0.7f)
                {
                    brain.StuckCheckTimer = 0f;
                    if (brain.State == FpsBotState.Patrol || brain.State == FpsBotState.TakeCover)
                    {
                        float movedSq = (vis.transform.position - brain.LastCheckPos).sqrMagnitude;
                        if (movedSq < 0.08f)
                        {
                            brain.StuckCount++;
                            brain.MoveTarget = PickCoverPoint(vis.transform.position);
                            if (brain.StuckCount >= 3)
                            {
                                brain.StuckCount = 0;
                                vis.transform.position = PickBestBotSpawnPoint();
                            }
                        }
                        else
                        {
                            brain.StuckCount = 0;
                        }
                    }
                    brain.LastCheckPos = vis.transform.position;
                }

                // State transitions & behavior
                switch (brain.State)
                {
                    case FpsBotState.Patrol:
                        TickBotPatrol(brain, dt);
                        break;
                    case FpsBotState.Engage:
                        TickBotEngage(brain, playerEye, dt);
                        break;
                    case FpsBotState.Strafe:
                        TickBotStrafe(brain, playerEye, dt);
                        break;
                    case FpsBotState.TakeCover:
                        TickBotTakeCover(brain, dt);
                        break;
                    case FpsBotState.Reload:
                        TickBotReload(brain, dt);
                        break;
                }
            }
        }

        private void TickBotVisualsOnly(float dt)
        {
            for (int i = 0; i < _botBrains.Count; i++)
            {
                var vis = _botBrains[i].Visual;
                if (vis != null)
                    vis.TickVisualEffects(dt, _fpsCamera != null ? _fpsCamera.transform : null);
            }
        }

        private void TickBotPatrol(FpsBotBrain brain, float dt)
        {
            if (brain.HasLineOfSight)
            {
                brain.State = FpsBotState.Engage;
                brain.ReactionTimer = 0.34f;
                brain.StateTimer = 0f;
                return;
            }

            Vector3 target = brain.HasLastKnownPos ? brain.LastKnownPlayerPos : brain.MoveTarget;
            if (MoveBotToward(brain.Visual, target, 4.1f, dt))
            {
                brain.HasLastKnownPos = false;
                brain.MoveTarget = PickCoverPoint(brain.Visual.transform.position);
            }
        }

        private void TickBotEngage(FpsBotBrain brain, Vector3 playerEye, float dt)
        {
            var vis = brain.Visual;
            if (vis.AmmoInMag <= 0)
            {
                EnterBotReloadOrCover(brain);
                return;
            }

            if (vis.Hp <= 38)
            {
                brain.State = FpsBotState.TakeCover;
                brain.MoveTarget = PickCoverPointAwayFromPlayer(vis.transform.position);
                brain.StateTimer = 2.2f;
                return;
            }

            if (!brain.HasLineOfSight)
            {
                brain.State = FpsBotState.Patrol;
                return;
            }

            FaceBotToward(vis, _playerRig.position, dt);

            brain.ReactionTimer -= dt;
            brain.StateTimer += dt;
            if (brain.ReactionTimer <= 0f)
                TryBotFireAtPlayer(brain, playerEye, dt);

            if (brain.StateTimer >= 1.35f)
            {
                brain.State = FpsBotState.Strafe;
                brain.StrafeTimer = UnityEngine.Random.Range(0.75f, 1.4f);
                brain.StrafeDir = UnityEngine.Random.value > 0.5f ? 1f : -1f;
                brain.StateTimer = 0f;
            }
        }

        private void TickBotStrafe(FpsBotBrain brain, Vector3 playerEye, float dt)
        {
            var vis = brain.Visual;
            if (vis.AmmoInMag <= 0)
            {
                EnterBotReloadOrCover(brain);
                return;
            }

            if (!brain.HasLineOfSight)
            {
                brain.State = FpsBotState.Patrol;
                return;
            }

            FaceBotToward(vis, _playerRig.position, dt);

            Vector3 strafeVec = vis.transform.right * brain.StrafeDir;
            MoveBotDirection(vis, strafeVec, 3.4f, dt);
            TryBotFireAtPlayer(brain, playerEye, dt);

            brain.StrafeTimer -= dt;
            if (brain.StrafeTimer <= 0f)
            {
                brain.State = vis.Hp < 45 ? FpsBotState.TakeCover : FpsBotState.Engage;
                brain.StateTimer = 0f;
                if (brain.State == FpsBotState.TakeCover)
                    brain.MoveTarget = PickCoverPointAwayFromPlayer(vis.transform.position);
            }
        }

        private void TickBotTakeCover(FpsBotBrain brain, float dt)
        {
            bool arrived = MoveBotToward(brain.Visual, brain.MoveTarget, 5.1f, dt);
            brain.StateTimer -= dt;
            if (arrived || brain.StateTimer <= 0f)
            {
                if (brain.Visual.AmmoInMag < 12)
                {
                    brain.State = FpsBotState.Reload;
                    brain.ReloadTimer = 1.6f;
                }
                else
                {
                    brain.State = brain.HasLineOfSight ? FpsBotState.Engage : FpsBotState.Patrol;
                    brain.ReactionTimer = 0.25f;
                    brain.StateTimer = 0f;
                }
            }
        }

        private void TickBotReload(FpsBotBrain brain, float dt)
        {
            brain.ReloadTimer -= dt;
            if (brain.ReloadTimer <= 0f)
            {
                brain.Visual.AmmoInMag = 24;
                brain.State = brain.HasLineOfSight ? FpsBotState.Engage : FpsBotState.Patrol;
                brain.ReactionTimer = 0.28f;
                brain.StateTimer = 0f;
            }
        }

        private void EnterBotReloadOrCover(FpsBotBrain brain)
        {
            brain.State = FpsBotState.TakeCover;
            brain.MoveTarget = PickCoverPointAwayFromPlayer(brain.Visual.transform.position);
            brain.StateTimer = 1.8f;
        }

        private void TryBotFireAtPlayer(FpsBotBrain brain, Vector3 playerEye, float dt)
        {
            brain.FireCooldown -= dt;
            if (brain.FireCooldown > 0f) return;

            var vis = brain.Visual;
            vis.AmmoInMag--;
            brain.FireCooldown = UnityEngine.Random.Range(0.55f, 1.05f);

            Vector3 muzzle = vis.MuzzlePosition;
            Vector3 toPlayer = (playerEye - Vector3.up * 0.25f) - muzzle;
            float dist = toPlayer.magnitude;
            if (dist < 0.01f) return;

            Vector3 baseDir = toPlayer / dist;
            Vector3 right = Vector3.Cross(Vector3.up, baseDir).normalized;
            Vector3 up = Vector3.Cross(baseDir, right).normalized;
            Vector3 shotDir = ComputeSpreadDirection(baseDir, right, up, 3.6f);

            Vector3 endPoint = muzzle + shotDir * 60f;
            int hits = Physics.RaycastNonAlloc(muzzle, shotDir, _rayBuffer, 60f, ~0, QueryTriggerInteraction.Ignore);
            SortHitsByDistance(hits);

            bool hitPlayer = false;
            for (int h = 0; h < hits; h++)
            {
                var hit = _rayBuffer[h];
                if (hit.collider == null) continue;
                if (hit.collider.transform.IsChildOf(vis.transform)) continue;

                endPoint = hit.point;
                if (_playerRig != null && (hit.collider.transform == _playerRig || hit.collider.transform.IsChildOf(_playerRig)))
                {
                    hitPlayer = true;
                    ApplyDamageToPlayer(11, vis.transform.position, vis.BotName, brain);
                }
                else
                {
                    SpawnImpact(hit.point, hit.normal);
                }
                break;
            }

            // Fallback proximity check if player rig has small collider in test scene
            if (!hitPlayer && dist < 32f && Vector3.Dot(shotDir, baseDir) > 0.9965f && brain.HasLineOfSight)
            {
                endPoint = playerEye - Vector3.up * 0.2f;
                ApplyDamageToPlayer(10, vis.transform.position, vis.BotName, brain);
            }

            vis.TriggerMuzzleFlash();
            SpawnTracer(muzzle, endPoint, new Color(1f, 0.28f, 0.24f, 1f));

            var opt = AudioPlayOptions.DefaultSfx;
            opt.Volume = 0.58f;
            opt.PitchVariance = 0.12f;
            opt.SpatialBlend = 1f;
            _audio.PlayAtPosition("sfx_fps_rifle", muzzle, opt);
        }

        private void ApplyDamageToPlayer(int rawDamage, Vector3 attackerPos, string attackerName, FpsBotBrain attackerBrain)
        {
            if (_state.PlayerHp.Value <= 0) return;

            int armor = _state.PlayerArmor.Value;
            int hpDamage = rawDamage;
            if (armor > 0)
            {
                int absorbed = Mathf.Min(armor, Mathf.CeilToInt(rawDamage * 0.45f));
                _state.PlayerArmor.Value = armor - absorbed;
                hpDamage = Mathf.Max(1, rawDamage - absorbed);
            }

            _state.PlayerHp.Value = Mathf.Max(0, _state.PlayerHp.Value - hpDamage);
            _bus.Publish(new FpsPlayerDamagedEvent(hpDamage, attackerPos));

            if (_state.PlayerHp.Value <= 0)
                HandlePlayerKilled(attackerName, attackerBrain);
        }

        private void NotifyBotDamaged(FpsBotVisual bot)
        {
            for (int i = 0; i < _botBrains.Count; i++)
            {
                var b = _botBrains[i];
                if (b.Visual != bot) continue;
                b.LastKnownPlayerPos = _playerRig.position;
                b.HasLastKnownPos = true;
                b.MemoryTimer = 5f;
                if (b.State == FpsBotState.Patrol)
                {
                    b.State = bot.Hp < 45 ? FpsBotState.TakeCover : FpsBotState.Engage;
                    b.ReactionTimer = 0.18f;
                    if (b.State == FpsBotState.TakeCover)
                        b.MoveTarget = PickCoverPointAwayFromPlayer(bot.transform.position);
                }
                break;
            }
        }

        private void HandleBotKilled(FpsBotVisual bot, WeaponConfig cfg, bool isHeadshot)
        {
            _state.PlayerScore.Value++;
            _state.Career.TotalKills++;
            if (isHeadshot) _state.Career.TotalHeadshots++;

            int reward = cfg.KillReward + (isHeadshot ? 100 : 0);
            _state.Credits.Value += reward;
            _state.Career.CreditsEarned += reward;

            string hsTag = isHeadshot ? " [HEADSHOT]" : string.Empty;
            _state.PushKillFeed($"[YOU] ({cfg.DisplayName}){hsTag} -> {bot.BotName} (+{reward} Cr)");
            _bus.Publish(new FpsKillEvent("YOU", bot.BotName, cfg.DisplayName, isHeadshot));

            for (int i = 0; i < _botBrains.Count; i++)
            {
                if (_botBrains[i].Visual == bot)
                {
                    _botBrains[i].Deaths++;
                    _botBrains[i].State = FpsBotState.Respawn;
                    _botBrains[i].RespawnTimer = 2.6f;
                    bot.SetAliveVisuals(false);
                    break;
                }
            }

            RebuildScoreboardRows();
            SaveCareerDirty();

            if (_state.PlayerScore.Value >= _state.TargetScoreToWinRound)
            {
                _state.Career.RoundsWon++;
                SaveCareerDirty();
            }
        }

        private void HandlePlayerKilled(string attackerName, FpsBotBrain attackerBrain)
        {
            _state.BotScore.Value++;
            _state.Career.TotalDeaths++;
            if (attackerBrain != null)
            {
                attackerBrain.Kills++;
                attackerBrain.Score += 100;
            }

            _state.PushKillFeed($"[{attackerName}] -> YOU");
            _bus.Publish(new FpsKillEvent(attackerName, "YOU", "Tactical Carbine", false));
            RebuildScoreboardRows();
            SaveCareerDirty();

            _state.PlayerHp.Value = 100;
            _state.PlayerArmor.Value = 50;
            TeleportPlayer(_playerSpawnPos);
        }

        private void RespawnBot(FpsBotBrain brain)
        {
            Vector3 pos = PickBestBotSpawnPoint();
            var vis = brain.Visual;
            vis.transform.position = pos;
            vis.Hp = vis.MaxHp;
            vis.AmmoInMag = 24;
            vis.SpawnInvulnTimer = 1.5f;
            vis.SetAliveVisuals(true);
            vis.RefreshHealthBar();

            brain.State = FpsBotState.Patrol;
            brain.MoveTarget = PickCoverPoint(pos);
            brain.LastCheckPos = pos;
            brain.StuckCount = 0;
            RebuildScoreboardRows();
        }

        private bool CheckBotLineOfSight(FpsBotVisual bot, Vector3 playerEye)
        {
            Vector3 origin = bot.EyePosition;
            Vector3 toPlayer = playerEye - origin;
            float dist = toPlayer.magnitude;
            if (dist > 40f || dist < 0.05f) return false;

            Vector3 dir = toPlayer / dist;
            int count = Physics.RaycastNonAlloc(origin, dir, _rayBuffer, dist, ~0, QueryTriggerInteraction.Ignore);
            SortHitsByDistance(count);

            for (int i = 0; i < count; i++)
            {
                var col = _rayBuffer[i].collider;
                if (col == null) continue;
                if (col.transform.IsChildOf(bot.transform)) continue;
                if (_playerRig != null && (col.transform == _playerRig || col.transform.IsChildOf(_playerRig)))
                    return true;
                return false; // Blocked by arena cover wall
            }
            return true;
        }

        private bool MoveBotToward(FpsBotVisual vis, Vector3 target, float speed, float dt)
        {
            Vector3 toTarget = target - vis.transform.position;
            toTarget.y = 0f;
            if (toTarget.sqrMagnitude < 1.1f)
                return true;

            Vector3 dir = toTarget.normalized;
            FaceDirection(vis, dir, dt);
            MoveBotDirection(vis, dir, speed, dt);
            return false;
        }

        private void MoveBotDirection(FpsBotVisual vis, Vector3 dir, float speed, float dt)
        {
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.001f) return;
            dir.Normalize();

            // Check obstacle ahead before stepping so bots slide around crates/walls cleanly
            Vector3 checkOrigin = vis.transform.position + Vector3.up * 0.9f;
            int obsHits = Physics.RaycastNonAlloc(checkOrigin, dir, _rayBuffer, 1.05f, ~0, QueryTriggerInteraction.Ignore);
            if (obsHits > 0)
            {
                bool blocked = false;
                for (int i = 0; i < obsHits; i++)
                {
                    var col = _rayBuffer[i].collider;
                    if (col != null && !col.transform.IsChildOf(vis.transform))
                    {
                        blocked = true;
                        break;
                    }
                }
                if (blocked)
                {
                    dir = Vector3.Cross(Vector3.up, dir).normalized;
                }
            }

            Vector3 next = vis.transform.position + dir * (speed * dt);
            next.x = Mathf.Clamp(next.x, -19.5f, 19.5f);
            next.z = Mathf.Clamp(next.z, -15.5f, 15.5f);
            next.y = 0.05f;
            vis.transform.position = next;
        }

        private static void FaceBotToward(FpsBotVisual vis, Vector3 worldPos, float dt)
        {
            Vector3 to = worldPos - vis.transform.position;
            to.y = 0f;
            if (to.sqrMagnitude > 0.001f)
                FaceDirection(vis, to.normalized, dt);
        }

        private static void FaceDirection(FpsBotVisual vis, Vector3 flatDir, float dt)
        {
            Quaternion targetRot = Quaternion.LookRotation(flatDir, Vector3.up);
            vis.transform.rotation = Quaternion.Slerp(vis.transform.rotation, targetRot, 1f - Mathf.Exp(-10f * dt));
        }

        private Vector3 PickCoverPoint(Vector3 currentPos)
        {
            if (_coverPoints == null || _coverPoints.Length == 0)
                return new Vector3(UnityEngine.Random.Range(-14f, 14f), 0.05f, UnityEngine.Random.Range(-10f, 12f));

            int start = UnityEngine.Random.Range(0, _coverPoints.Length);
            for (int i = 0; i < _coverPoints.Length; i++)
            {
                var pt = _coverPoints[(start + i) % _coverPoints.Length];
                if ((pt - currentPos).sqrMagnitude > 16f)
                    return pt;
            }
            return _coverPoints[start];
        }

        private Vector3 PickCoverPointAwayFromPlayer(Vector3 botPos)
        {
            if (_coverPoints == null || _coverPoints.Length == 0)
                return PickCoverPoint(botPos);

            Vector3 best = _coverPoints[0];
            float bestScore = float.MinValue;
            Vector3 playerPos = _playerRig != null ? _playerRig.position : Vector3.zero;
            for (int i = 0; i < _coverPoints.Length; i++)
            {
                var pt = _coverPoints[i];
                float distToPlayer = Vector3.Distance(pt, playerPos);
                float distToBot = Vector3.Distance(pt, botPos);
                float score = distToPlayer - distToBot * 0.45f;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = pt;
                }
            }
            return best;
        }

        private Vector3 PickBestBotSpawnPoint()
        {
            if (_botSpawnPoints == null || _botSpawnPoints.Length == 0)
                return new Vector3(0f, 0.05f, 14f);

            Vector3 playerPos = _playerRig != null ? _playerRig.position : Vector3.zero;
            Vector3 best = _botSpawnPoints[0];
            float bestDist = -1f;
            for (int i = 0; i < _botSpawnPoints.Length; i++)
            {
                float d = (_botSpawnPoints[i] - playerPos).sqrMagnitude + UnityEngine.Random.Range(0f, 12f);
                if (d > bestDist)
                {
                    bestDist = d;
                    best = _botSpawnPoints[i];
                }
            }
            return best;
        }
    }
}
