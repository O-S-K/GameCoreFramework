using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    /// <summary>
    /// Centralized horde simulation driving ALL entities (enemies, boss telegraphs, 4 auto-weapons,
    /// projectiles, orbiting sawblades, lightning bolts, fireballs, XP gems, field pickups, VFX, camera shake)
    /// inside ONE ITickable loop with zero per-entity MonoBehaviour.Update() scripts.
    /// </summary>
    public sealed partial class SurvivorSimulationSystem : ITickable, ILateTickable, IUnscaledTickable, ITickGrouped, IDisposable
    {
        public TickGroup TickGroup => TickGroup.Gameplay;
        public const string GroupEnemies = "Survivor_Enemies";
        public const string GroupBosses = "Survivor_Bosses";
        public const string GroupBullets = "Survivor_Bullets";
        public const string GroupEnemyOrbs = "Survivor_EnemyOrbs";
        public const string GroupSawblades = "Survivor_Sawblades";
        public const string GroupGems = "Survivor_XpGems";
        public const string GroupPickups = "Survivor_Pickups";
        public const string GroupVfx = "Survivor_Vfx";
        public const string GroupTelegraphs = "Survivor_Telegraphs";

        private const float ArenaLimit = 56f;
        private const string PauseReasonLevelUp = "levelup";
        private const string PauseReasonPauseMenu = "pause_menu";
        private const string PauseReasonGameOver = "game_over";

        private readonly SurvivorRunState _state;
        private readonly IPrefabPoolService _pool;
        private readonly IAudioService _audio;
        private readonly IEventBus _bus;
        private readonly IAutoSaveService _autoSave;
        private readonly IUIService _ui;
        private readonly IConfigRepository<string, UpgradeConfig> _upgrades;
        private readonly SurvivorPauseCoordinator _pause;

        /// <summary>
        /// 10x Horde Stress Test multiplier (scales simultaneous enemies, spawn batch, projectile count, and damage by 10x).
        /// </summary>
        public int HordeMultiplier = 10;

        private readonly SwapBackList<SurvivorEnemyVisual> _enemies = new(1300);
        private readonly SwapBackList<SurvivorBulletVisual> _bullets = new(1650);
        private readonly List<SurvivorBulletVisual> _enemyOrbs = new(128);
        private readonly List<SurvivorSawbladeVisual> _sawblades = new(16);
        private readonly SwapBackList<SurvivorXpGemVisual> _gems = new(520);
        private readonly List<SurvivorPickupVisual> _pickups = new(32);
        private readonly List<SurvivorTransientVfxVisual> _transientVfx = new(128);
        private readonly SpatialHashGrid2D _grid = new(halfWorld: 60f, cellSize: 2.5f, maxEntries: 2048);
        private readonly HashSet<uint> _chainVisited = new();
        private readonly List<GameObject> _runtimeFallbacks = new(8);

        private int _vfxSpawnedThisFrame;
        private int _dmgEventsThisFrame;
        private float _gemSfxCooldown;
        private float _metaDirtyCooldown;
        private int _tickFrame;

        private Transform _player;
        private Camera _topDownCam;

        private SurvivorEnemyVisual _enemyPrefab;
        private SurvivorBulletVisual _bulletPrefab;
        private SurvivorBulletVisual _enemyOrbPrefab;
        private SurvivorSawbladeVisual _sawbladePrefab;
        private SurvivorTransientVfxVisual _lightningBeamPrefab;
        private SurvivorBulletVisual _fireballPrefab;
        private SurvivorBossTelegraphVisual _bossTelegraphPrefab;
        private SurvivorXpGemVisual _gemPrefab;
        private SurvivorPickupVisual _pickupPrefab;
        private GameObject _hitBurstVfxPrefab;

        private uint _nextGeneration = 1;
        private float _spawnTimer;
        private float _waveTimer;
        private float _fieldDropTimer = 14f;
        private float _damageInvulnTimer;

        // 4 Auto-Weapon Timers
        private float _kunaiTimer;
        private float _sawOrbitAngleDeg;
        private float _lightningTimer = 1.4f;
        private float _fireballTimer = 2.0f;

        // Camera & Trauma Shake
        private Vector3 _camOffset = new(0f, 20f, -11.5f);
        private float _trauma;
        private float _noiseClock;
        private bool _isRunEnded;
        private SurvivorEnemyVisual _activeBoss;

        // Archetype Palette
        private static readonly Color ColorSwarmer = new(0.88f, 0.22f, 0.22f);
        private static readonly Color ColorCharger = new(0.98f, 0.48f, 0.12f);
        private static readonly Color ColorChargerWindup = new(1.00f, 0.92f, 0.30f);
        private static readonly Color ColorSpitter = new(0.24f, 0.78f, 0.34f);
        private static readonly Color ColorBoss = new(0.62f, 0.16f, 0.86f);
        private static readonly Color ColorHitFlash = new(1.00f, 0.98f, 0.92f);

        private static readonly Color ColorGemSmall = new(0.22f, 0.96f, 0.42f);
        private static readonly Color ColorGemMed = new(0.20f, 0.74f, 1.00f);
        private static readonly Color ColorGemBoss = new(1.00f, 0.82f, 0.18f);

        private static readonly Color ColorPickupMagnet = new(0.18f, 0.86f, 1.00f);
        private static readonly Color ColorPickupMedkit = new(0.32f, 0.96f, 0.48f);
        private static readonly Color ColorPickupBomb = new(1.00f, 0.24f, 0.26f);
        private static readonly Color ColorPickupGold = new(1.00f, 0.84f, 0.20f);

        private static readonly string[] BossNames =
        {
            "IRON BEHEMOTH",
            "CRIMSON OVERLORD",
            "VOID JUGGERNAUT",
            "ABYSSAL TITAN"
        };

        public Transform PlayerTransform => _player;
        public Camera TopDownCamera => _topDownCam;
        public SurvivorPauseCoordinator Pause => _pause;
        public int ActiveEnemyCount => _enemies.Count;
        public int ActiveBulletCount => _bullets.Count;
        public int ActiveGemCount => _gems.Count;
        public event Action<float> OnAfterCameraLateTick;

        public SurvivorSimulationSystem(
            SurvivorRunState state,
            IPrefabPoolService pool,
            IAudioService audio,
            IEventBus bus,
            IAutoSaveService autoSave,
            ITimeService time,
            IUIService ui,
            IConfigRepository<string, UpgradeConfig> upgrades,
            SurvivorPauseCoordinator pause = null)
        {
            _state = state;
            _pool = pool;
            _audio = audio;
            _bus = bus;
            _autoSave = autoSave;
            _ui = ui;
            _upgrades = upgrades;
            _pause = pause ?? new SurvivorPauseCoordinator(time);
            _autoSave?.RegisterSource("survivor_meta", () => _state.MetaSave, StorageOptions.Secure("Survivor_Meta", compress: true), defaultDebounceSeconds: 2.0f);
        }

        /// <summary>Backward-compatible setup signature used by existing tests/callers.</summary>
        public void SetupRuntimeScene(
            Transform player,
            Camera cam,
            SurvivorEnemyVisual enemyPrefab,
            SurvivorBulletVisual bulletPrefab,
            SurvivorXpGemVisual gemPrefab,
            GameObject vfxPrefab)
        {
            SetupRuntimeScene(new SurvivorSceneSetup
            {
                Player = player,
                TopDownCamera = cam,
                EnemyPrefab = enemyPrefab,
                BulletPrefab = bulletPrefab,
                GemPrefab = gemPrefab,
                HitBurstVfxPrefab = vfxPrefab
            });
        }

        public void SetupRuntimeScene(SurvivorSceneSetup setup)
        {
            _player = setup.Player;
            _topDownCam = setup.TopDownCamera;

            _enemyPrefab = setup.EnemyPrefab;
            _bulletPrefab = setup.BulletPrefab;
            _gemPrefab = setup.GemPrefab;
            _hitBurstVfxPrefab = setup.HitBurstVfxPrefab;

            _enemyOrbPrefab = setup.EnemyOrbPrefab != null ? setup.EnemyOrbPrefab : CreateFallbackEnemyOrbPrefab();
            _sawbladePrefab = setup.SawbladePrefab != null ? setup.SawbladePrefab : CreateFallbackSawbladePrefab();
            _lightningBeamPrefab = setup.LightningBeamPrefab != null ? setup.LightningBeamPrefab : CreateFallbackLightningPrefab();
            _fireballPrefab = setup.FireballPrefab != null ? setup.FireballPrefab : CreateFallbackFireballPrefab();
            _bossTelegraphPrefab = setup.BossTelegraphPrefab != null ? setup.BossTelegraphPrefab : CreateFallbackTelegraphPrefab();
            _pickupPrefab = setup.PickupPrefab != null ? setup.PickupPrefab : CreateFallbackPickupPrefab();

            _pool.RegisterSceneBoundGroup(GroupEnemies);
            _pool.RegisterSceneBoundGroup(GroupBosses);
            _pool.RegisterSceneBoundGroup(GroupBullets);
            _pool.RegisterSceneBoundGroup(GroupEnemyOrbs);
            _pool.RegisterSceneBoundGroup(GroupSawblades);
            _pool.RegisterSceneBoundGroup(GroupGems);
            _pool.RegisterSceneBoundGroup(GroupPickups);
            _pool.RegisterSceneBoundGroup(GroupVfx);
            _pool.RegisterSceneBoundGroup(GroupTelegraphs);

            int mult = Mathf.Max(1, HordeMultiplier);
            if (_enemyPrefab != null)
                _pool.Prewarm(_enemyPrefab.gameObject, Mathf.Min(240, 32 * mult), GroupEnemies, maxSize: 125 * mult + 10, PoolLimitMode.RecycleOldest);
            if (_bulletPrefab != null)
                _pool.Prewarm(_bulletPrefab.gameObject, Mathf.Min(240, 36 * mult), GroupBullets, maxSize: 160 * mult, PoolLimitMode.RecycleOldest);
            if (_enemyOrbPrefab != null)
                _pool.Prewarm(_enemyOrbPrefab.gameObject, 24, GroupEnemyOrbs, maxSize: 120, PoolLimitMode.RecycleOldest);
            if (_sawbladePrefab != null)
                _pool.Prewarm(_sawbladePrefab.gameObject, 8, GroupSawblades, maxSize: 16, PoolLimitMode.Expand);
            if (_lightningBeamPrefab != null)
                _pool.Prewarm(_lightningBeamPrefab.gameObject, 16, GroupVfx, maxSize: 64, PoolLimitMode.RecycleOldest);
            if (_fireballPrefab != null)
                _pool.Prewarm(_fireballPrefab.gameObject, 24, GroupBullets, maxSize: 24 * mult, PoolLimitMode.RecycleOldest);
            if (_bossTelegraphPrefab != null)
                _pool.Prewarm(_bossTelegraphPrefab.gameObject, 2, GroupTelegraphs, maxSize: 4, PoolLimitMode.Expand);
            if (_gemPrefab != null)
                _pool.Prewarm(_gemPrefab.gameObject, 120, GroupGems, maxSize: 500, PoolLimitMode.RecycleOldest);
            if (_pickupPrefab != null)
                _pool.Prewarm(_pickupPrefab.gameObject, 8, GroupPickups, maxSize: 24, PoolLimitMode.RecycleOldest);
            if (_hitBurstVfxPrefab != null)
                _pool.Prewarm(_hitBurstVfxPrefab, 32, GroupVfx, maxSize: 96, PoolLimitMode.RecycleOldest);

            SyncSawbladeCount();
        }

        public void AddTrauma(float amount)
        {
            _trauma = Mathf.Clamp01(_trauma + amount);
        }

        public void OpenPauseTalentShop()
        {
            if (_isRunEnded) return;
            if (_pause.HasLock(PauseReasonPauseMenu) || _pause.HasLock(PauseReasonLevelUp) || _pause.HasLock(PauseReasonGameOver)) return;
            if (_ui.IsOpen<SurvivorPauseTalentPopupView>() || _ui.IsOpen<SurvivorUpgradePopupView>() || _ui.IsOpen<SurvivorGameOverPopupView>()) return;
            if (_ui.PendingPopupCount > 0) return;

            _pause.Acquire(PauseReasonPauseMenu);
            _audio.Play("sfx_ui_click");
            _ui.Open<SurvivorPauseTalentPopupView>(
                new SurvivorPauseTalentModel(
                    onResume: ClosePauseTalentShop,
                    onRestart: () =>
                    {
                        ClosePauseTalentShop();
                        RestartRun();
                    },
                    onClosedUnexpectedly: () => _pause.ReleaseAllForReason(PauseReasonPauseMenu)),
                new UIOpenOptions
                {
                    HidePreviousOnSameLayer = false,
                    PushToHistory = false,
                    BlockInputDuringTransition = true
                });
        }

        public void ClosePauseTalentShop()
        {
            if (_ui.IsOpen<SurvivorPauseTalentPopupView>())
                _ui.Close<SurvivorPauseTalentPopupView>();
            _pause.ReleaseAllForReason(PauseReasonPauseMenu);
        }

        public void RestartRun()
        {
            _isRunEnded = false;
            _activeBoss = null;
            _trauma = 0f;
            _spawnTimer = 0.2f;
            _waveTimer = 0f;
            _fieldDropTimer = 14f;
            _damageInvulnTimer = 0.5f;
            _kunaiTimer = 0f;
            _lightningTimer = 1.2f;
            _fireballTimer = 1.8f;

            _pool.DespawnGroup(GroupEnemies);
            _pool.DespawnGroup(GroupBosses);
            _pool.DespawnGroup(GroupBullets);
            _pool.DespawnGroup(GroupEnemyOrbs);
            _pool.DespawnGroup(GroupSawblades);
            _pool.DespawnGroup(GroupGems);
            _pool.DespawnGroup(GroupPickups);
            _pool.DespawnGroup(GroupVfx);
            _pool.DespawnGroup(GroupTelegraphs);

            _enemies.Clear();
            _bullets.Clear();
            _enemyOrbs.Clear();
            _sawblades.Clear();
            _gems.Clear();
            _pickups.Clear();
            _transientVfx.Clear();

            if (_player != null)
            {
                _player.position = new Vector3(0f, 0.8f, 0f);
                _player.rotation = Quaternion.identity;
            }

            _state.ResetForNewRun();
            _ui.CloseAllAsync(UILayer.Popup).Forget();
            _pause.ClearAll();
            SyncSawbladeCount();
        }

        // ===========================
        // UNSCALED TICK (Esc / P Pause Toggle)
        // ===========================
        public void UnscaledTick(float unscaledDt)
        {
            if (_player == null) return;

            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.P))
            {
                if (_ui.IsOpen<SurvivorPauseTalentPopupView>())
                {
                    _ui.GoBackAsync().Forget();
                }
                else if (!_isRunEnded &&
                         !_pause.HasLock(PauseReasonLevelUp) &&
                         !_pause.HasLock(PauseReasonPauseMenu) &&
                         !_pause.HasLock(PauseReasonGameOver) &&
                         _ui.PendingPopupCount == 0 &&
                         !_ui.IsOpen<SurvivorUpgradePopupView>() &&
                         !_ui.IsOpen<SurvivorGameOverPopupView>())
                {
                    OpenPauseTalentShop();
                }
            }
        }

        // ===========================
        // CENTRALIZED GAMEPLAY TICK (0 Update() on entities!)
        // ===========================
        public void Tick(float rawDt)
        {
            if (_player == null || _isRunEnded) return;

            _vfxSpawnedThisFrame = 0;
            _dmgEventsThisFrame = 0;
            _tickFrame++;
            float dt = Mathf.Min(rawDt, 0.05f);
            if (_gemSfxCooldown > 0f) _gemSfxCooldown -= dt;
            if (_metaDirtyCooldown > 0f) _metaDirtyCooldown -= dt;
            _state.ElapsedSeconds.Value += dt;
            _damageInvulnTimer = Mathf.Max(0f, _damageInvulnTimer - dt);
            _trauma = Mathf.Max(0f, _trauma - 2.2f * dt);
            _noiseClock += dt * 22f;

            MovePlayer(dt);
            UpdateWavesAndSpawning(dt);

            RebuildSpatialGrid();

            UpdateAutoKunai(dt);
            UpdateOrbitingSawblades(dt);
            UpdateChainLightning(dt);
            UpdateExplosiveFireball(dt);

            UpdateBullets(dt);
            UpdateEnemyOrbs(dt);
            UpdateEnemiesAndBosses(dt);

            // Edge-case #02: If Hero died on this tick, abort pickup collection so Level-Up never overrides Game Over!
            if (_isRunEnded) return;

            UpdateXpGems(dt);
            UpdateFieldPickups(dt);
            UpdateTransientVfx(dt);
        }

        public void LateTick(float rawDt)
        {
            if (_player == null || _topDownCam == null) return;

            float dt = Mathf.Min(rawDt, 0.05f);
            Vector3 desired = _player.position + _camOffset;
            float smooth = 1f - Mathf.Exp(-9.5f * dt);
            Vector3 pos = Vector3.Lerp(_topDownCam.transform.position, desired, smooth);

            if (_trauma > 0.001f)
            {
                float shakeAmp = _trauma * _trauma * 0.7f;
                float sx = (Mathf.PerlinNoise(_noiseClock, 1.3f) - 0.5f) * 2f * shakeAmp;
                float sz = (Mathf.PerlinNoise(4.7f, _noiseClock) - 0.5f) * 2f * shakeAmp;
                pos.x += sx;
                pos.z += sz;
            }

            _topDownCam.transform.position = pos;
            _topDownCam.transform.LookAt(_player.position + Vector3.up * 0.4f);
            OnAfterCameraLateTick?.Invoke(dt);
        }

        private void MovePlayer(float dt)
        {
            float h = Input.GetAxisRaw("Horizontal");
            float v = Input.GetAxisRaw("Vertical");
            Vector3 dir = new Vector3(h, 0f, v);
            if (dir.sqrMagnitude > 0.001f)
            {
                dir.Normalize();
                Vector3 next = _player.position + dir * (_state.MoveSpeed * dt);
                next.x = Mathf.Clamp(next.x, -ArenaLimit, ArenaLimit);
                next.z = Mathf.Clamp(next.z, -ArenaLimit, ArenaLimit);
                _player.position = next;

                Quaternion targetRot = Quaternion.LookRotation(dir, Vector3.up);
                _player.rotation = Quaternion.Slerp(_player.rotation, targetRot, Mathf.Min(1f, 14f * dt));
            }
        }

        // ===========================
        // SPATIAL HASH GRID REBUILD
        // ===========================
        private void RebuildSpatialGrid()
        {
            _grid.Clear();
            for (int i = _enemies.Count - 1; i >= 0; i--)
            {
                var e = _enemies[i];
                if (e == null || !e.IsActiveInSim || e.Hp <= 0)
                {
                    if (e != null && e.ActiveTelegraph != null)
                    {
                        _pool.Despawn(e.ActiveTelegraph);
                        e.ActiveTelegraph = null;
                    }
                    _enemies.RemoveAt(i);
                    continue;
                }
                _grid.Insert(i, e.CachedPos);
            }
        }

        private void ApplyDamageToPlayer(int damage, float trauma, bool ignoreIFrames = false)
        {
            if (_isRunEnded) return;
            if (!ignoreIFrames && _damageInvulnTimer > 0f) return;

            _damageInvulnTimer = 0.48f;
            int actual = Mathf.Max(1, damage);
            _state.Hp.Value = Mathf.Max(0, _state.Hp.Value - actual);
            AddTrauma(trauma);
            _bus.Publish(new SurvivorDamageDealtEvent(_player.position + Vector3.up * 1.4f, actual, isCrit: false, isPlayerHit: true, isHeal: false));

            if (_state.Hp.Value <= 0)
            {
                TriggerGameOver();
            }
        }

        public void TriggerGameOver()
        {
            if (_isRunEnded) return;
            _isRunEnded = true;

            bool isNewRecord = false;
            if (_state.Kills.Value > _state.MetaSave.BestKills)
            {
                _state.MetaSave.BestKills = _state.Kills.Value;
                isNewRecord = true;
            }
            if (_state.ElapsedSeconds.Value > _state.MetaSave.BestTimeSeconds)
            {
                _state.MetaSave.BestTimeSeconds = _state.ElapsedSeconds.Value;
                isNewRecord = true;
            }
            if (_state.Wave.Value > _state.MetaSave.HighestWave)
            {
                _state.MetaSave.HighestWave = _state.Wave.Value;
                isNewRecord = true;
            }

            MarkMetaDirty(force: true);
            _autoSave.FlushAllImmediate();

            _pause.Acquire(PauseReasonGameOver);
            _bus.Publish(new SurvivorRunEndedEvent(false, _state.Kills.Value, _state.Wave.Value, _state.ElapsedSeconds.Value, _state.GoldThisRun.Value, isNewRecord));

            _ui.CloseAllAsync(UILayer.Popup).Forget();
            _ui.Open<SurvivorGameOverPopupView>(new SurvivorGameOverModel(
                isVictory: false,
                kills: _state.Kills.Value,
                wave: _state.Wave.Value,
                elapsedSeconds: _state.ElapsedSeconds.Value,
                goldEarned: _state.GoldThisRun.Value,
                totalGold: _state.MetaSave.TotalGold,
                isNewRecord: isNewRecord,
                onRetry: RestartRun));
        }

        // ===========================
        // POOLED VFX (0 Update() scripts!)
        // ===========================
        private void SpawnHitBurstVfx(Vector3 pos)
        {
            if (_hitBurstVfxPrefab == null || _vfxSpawnedThisFrame >= 16) return;
            _vfxSpawnedThisFrame++;
            var fx = _pool.Spawn(_hitBurstVfxPrefab, pos, Quaternion.identity, null, GroupVfx, 96, PoolLimitMode.RecycleOldest);
            if (fx != null) _pool.DespawnAfter(fx, 0.25f);
        }

        private void SpawnLightningBeamVfx(Vector3 pos, float scale)
        {
            if (_lightningBeamPrefab == null) return;
            var beam = _pool.Spawn(_lightningBeamPrefab, new Vector3(pos.x, 0.1f, pos.z), Quaternion.identity, null, GroupVfx, 28, PoolLimitMode.RecycleOldest);
            if (beam == null) return;

            beam.Life = 0.20f;
            beam.MaxLife = 0.20f;
            beam.StartScale = new Vector3(scale * 0.7f, 1.0f, scale * 0.7f);
            beam.EndScale = new Vector3(0.05f, 1.0f, 0.05f);
            beam.AnimateScale = true;
            beam.transform.localScale = beam.StartScale;
            beam.SetTint(new Color(0.48f, 0.92f, 1.0f, 0.95f));
            if (!_transientVfx.Contains(beam)) _transientVfx.Add(beam);
        }

        private void SpawnExpandingRingVfx(Vector3 pos, float targetRadius, float duration, Color color)
        {
            if (_hitBurstVfxPrefab == null && _lightningBeamPrefab == null) return;
            var template = _lightningBeamPrefab;
            if (template == null) return;

            var ring = _pool.Spawn(template, new Vector3(pos.x, 0.2f, pos.z), Quaternion.identity, null, GroupVfx, 28, PoolLimitMode.RecycleOldest);
            if (ring == null) return;

            ring.Life = duration;
            ring.MaxLife = duration;
            ring.StartScale = new Vector3(0.5f, 0.08f, 0.5f);
            ring.EndScale = new Vector3(targetRadius * 1.8f, 0.08f, targetRadius * 1.8f);
            ring.AnimateScale = true;
            ring.transform.localScale = ring.StartScale;
            ring.SetTint(color);
            if (!_transientVfx.Contains(ring)) _transientVfx.Add(ring);
        }

        private void UpdateTransientVfx(float dt)
        {
            for (int i = _transientVfx.Count - 1; i >= 0; i--)
            {
                var vfx = _transientVfx[i];
                if (vfx == null || !vfx.gameObject.activeInHierarchy) { _transientVfx.RemoveAt(i); continue; }

                vfx.Life -= dt;
                if (vfx.Life <= 0f)
                {
                    _transientVfx.RemoveAt(i);
                    _pool.Despawn(vfx);
                    continue;
                }

                if (vfx.AnimateScale && vfx.MaxLife > 0.001f)
                {
                    float t = 1f - Mathf.Clamp01(vfx.Life / vfx.MaxLife);
                    vfx.transform.localScale = Vector3.Lerp(vfx.StartScale, vfx.EndScale, t);
                }
            }
        }

        private SurvivorEnemyVisual FindNearestEnemy(Vector3 from, float maxRange)
        {
            SurvivorEnemyVisual best = null;
            float bestSqr = maxRange * maxRange;
            for (int i = 0; i < _enemies.Count; i++)
            {
                var e = _enemies[i];
                if (e == null || !e.IsActiveInSim || e.Hp <= 0) continue;
                Vector3 d = e.CachedPos - from;
                float sqr = d.x * d.x + d.z * d.z;
                if (sqr < bestSqr)
                {
                    bestSqr = sqr;
                    best = e;
                }
            }
            return best;
        }

        private void MarkMetaDirty(bool force = false)
        {
            if (!force && _metaDirtyCooldown > 0f) return;
            _metaDirtyCooldown = 0.5f;
            _autoSave.MarkDirty("survivor_meta");
        }

        // ===========================
        // RUNTIME FALLBACK TEMPLATES (Used only in dynamic PlayMode tests without Editor Prefabs)
        // ===========================
        private SurvivorBulletVisual CreateFallbackEnemyOrbPrefab()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = "Fallback_EnemyOrb";
            go.transform.localScale = Vector3.one * 0.55f;
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            go.GetComponent<Renderer>().material.color = new Color(0.78f, 0.22f, 1.0f);
            go.SetActive(false);
            _runtimeFallbacks.Add(go);
            return go.AddComponent<SurvivorBulletVisual>();
        }

        private SurvivorSawbladeVisual CreateFallbackSawbladePrefab()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = "Fallback_Sawblade";
            go.transform.localScale = new Vector3(1.1f, 0.12f, 1.1f);
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            go.GetComponent<Renderer>().material.color = new Color(1.0f, 0.62f, 0.15f);
            go.SetActive(false);
            _runtimeFallbacks.Add(go);
            return go.AddComponent<SurvivorSawbladeVisual>();
        }

        private SurvivorTransientVfxVisual CreateFallbackLightningPrefab()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = "Fallback_LightningBeam";
            go.transform.localScale = new Vector3(0.45f, 8f, 0.45f);
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            go.GetComponent<Renderer>().material.color = new Color(0.42f, 0.90f, 1.0f);
            go.SetActive(false);
            _runtimeFallbacks.Add(go);
            return go.AddComponent<SurvivorTransientVfxVisual>();
        }

        private SurvivorBulletVisual CreateFallbackFireballPrefab()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = "Fallback_Fireball";
            go.transform.localScale = Vector3.one * 0.72f;
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            go.GetComponent<Renderer>().material.color = new Color(1.0f, 0.36f, 0.10f);
            go.SetActive(false);
            _runtimeFallbacks.Add(go);
            return go.AddComponent<SurvivorBulletVisual>();
        }

        private SurvivorBossTelegraphVisual CreateFallbackTelegraphPrefab()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = "Fallback_BossTelegraph";
            go.transform.localScale = new Vector3(4f, 0.04f, 4f);
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            go.GetComponent<Renderer>().material.color = new Color(1.0f, 0.12f, 0.18f, 0.45f);
            go.SetActive(false);
            _runtimeFallbacks.Add(go);
            return go.AddComponent<SurvivorBossTelegraphVisual>();
        }

        private SurvivorPickupVisual CreateFallbackPickupPrefab()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = "Fallback_PickupOrb";
            go.transform.localScale = Vector3.one * 0.7f;
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            go.GetComponent<Renderer>().material.color = ColorPickupMagnet;
            go.SetActive(false);
            _runtimeFallbacks.Add(go);
            return go.AddComponent<SurvivorPickupVisual>();
        }

        public void Dispose()
        {
            _enemies.Clear();
            _bullets.Clear();
            _enemyOrbs.Clear();
            _sawblades.Clear();
            _gems.Clear();
            _pickups.Clear();
            _transientVfx.Clear();

            for (int i = 0; i < _runtimeFallbacks.Count; i++)
            {
                if (_runtimeFallbacks[i] != null)
                    UnityEngine.Object.Destroy(_runtimeFallbacks[i]);
            }
            _runtimeFallbacks.Clear();
        }
    }
}
