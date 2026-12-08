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
    /// Centralized pure-C# FPS combat, physics movement, hitscan ballistics, and Tactical Bot AI engine.
    /// Driven by GameCore TickRunner (ITickable + IUnscaledTickable) — zero Update() calls on bots, bullets, or viewmodel!
    /// </summary>
    public sealed partial class FpsCombatSystem : ITickable, IUnscaledTickable, IDisposable
    {
        public const string GroupTracers = "FPS_Tracers";
        public const string GroupVfx = "FPS_VFX";
        public const string GroupBots = "FPS_Bots";

        private static readonly string[] BotCallsigns = { "Viper-1", "Ghost-2", "Reaper-3", "Titan-4" };

        private readonly FpsMatchState _state;
        private readonly IConfigRepository<string, WeaponConfig> _weapons;
        private readonly IPrefabPoolService _pool;
        private readonly IAudioService _audio;
        private readonly IEventBus _bus;
        private readonly IAutoSaveService _autoSave;
        private readonly ITimeService _time;
        private readonly IUIService _ui;
        private readonly IStorageService _storage;

        private readonly Dictionary<string, WeaponAmmoState> _ammoByWeapon = new(4);
        private readonly List<FpsTracerVisual> _activeTracers = new(48);
        private readonly List<FpsBotBrain> _botBrains = new(8);
        private readonly RaycastHit[] _rayBuffer = new RaycastHit[16];
        private readonly RaycastHit[] _ceilingBuffer = new RaycastHit[4];

        private Transform _playerRig;
        private CharacterController _charController;
        private Camera _fpsCamera;
        private FpsWeaponViewmodelRig _viewmodelRig;
        private GameObject _tracerPrefab;
        private GameObject _impactVfxPrefab;
        private GameObject _botPrefab;
        private Vector3 _playerSpawnPos = new(0f, 0.1f, -14f);
        private Vector3[] _botSpawnPoints;
        private Vector3[] _coverPoints;

        private WeaponConfig _currentWeapon;
        private CancellationTokenSource _reloadCts;
        private float _yaw;
        private float _pitch;
        private Vector2 _recoilCurrent;
        private Vector2 _recoilTarget;
        private float _sinceLastShot;
        private float _spreadBloom;
        private float _fireCooldown;
        private float _verticalVelocity;
        private float _coyoteTimer;
        private float _currentHeight = 1.8f;
        private float _currentEyeHeight = 1.62f;
        private bool _isCrouching;
        private bool _isAds;
        private bool _combatEnabled;
        private bool _scoreboardShownByTab;
        private bool _initialized;

        private const float HipFov = 70f;
        private const float StandingHeight = 1.8f;
        private const float CrouchHeight = 1.15f;
        private const float StandingEyeY = 1.62f;
        private const float CrouchEyeY = 1.02f;
        private const float Gravity = -18.6f;
        private const float JumpVelocity = 6.25f;

        public bool CombatEnabled
        {
            get => _combatEnabled;
            set => _combatEnabled = value;
        }

        public FpsCombatSystem(
            FpsMatchState state,
            IConfigRepository<string, WeaponConfig> weapons,
            IPrefabPoolService pool,
            IAudioService audio,
            IEventBus bus,
            IAutoSaveService autoSave,
            ITimeService time,
            IUIService ui = null,
            IStorageService storage = null)
        {
            _state = state;
            _weapons = weapons;
            _pool = pool;
            _audio = audio;
            _bus = bus;
            _autoSave = autoSave;
            _time = time;
            _ui = ui;
            _storage = storage;
        }

        public void SetupRuntimeScene(
            Transform playerRig,
            Camera fpsCamera,
            GameObject tracerPrefab,
            GameObject impactVfxPrefab,
            GameObject botPrefab)
        {
            SetupRuntimeScene(
                playerRig,
                fpsCamera,
                null,
                tracerPrefab,
                impactVfxPrefab,
                botPrefab,
                new Vector3(0f, 0.1f, -14f),
                null,
                null);
        }

        public void SetupRuntimeScene(
            Transform playerRig,
            Camera fpsCamera,
            FpsWeaponViewmodelRig viewmodelRig,
            GameObject tracerPrefab,
            GameObject impactVfxPrefab,
            GameObject botPrefab,
            Vector3 playerSpawnPos,
            Vector3[] botSpawnPoints,
            Vector3[] coverPoints)
        {
            _playerRig = playerRig;
            _fpsCamera = fpsCamera;
            _viewmodelRig = viewmodelRig;
            _tracerPrefab = tracerPrefab;
            _impactVfxPrefab = impactVfxPrefab;
            _botPrefab = botPrefab;
            _playerSpawnPos = playerSpawnPos;

            if (_playerRig != null)
            {
                _charController = _playerRig.GetComponent<CharacterController>();
                if (_charController == null)
                {
                    _charController = _playerRig.gameObject.AddComponent<CharacterController>();
                    _charController.height = StandingHeight;
                    _charController.radius = 0.42f;
                    _charController.center = new Vector3(0f, StandingHeight * 0.5f, 0f);
                    _charController.stepOffset = 0.35f;
                    _charController.slopeLimit = 45f;
                }
            }

            _botSpawnPoints = botSpawnPoints != null && botSpawnPoints.Length > 0
                ? botSpawnPoints
                : new[]
                {
                    new Vector3(-13f, 0.05f, 13f),
                    new Vector3(-4f, 0.05f, 14f),
                    new Vector3(5f, 0.05f, 14f),
                    new Vector3(13f, 0.05f, 13f)
                };

            _coverPoints = coverPoints != null && coverPoints.Length > 0
                ? coverPoints
                : new[]
                {
                    new Vector3(-14f, 0.05f, -5f),
                    new Vector3(-14f, 0.05f, 5f),
                    new Vector3(-7f, 0.05f, -3f),
                    new Vector3(-7f, 0.05f, 6f),
                    new Vector3(0f, 0.05f, -4f),
                    new Vector3(0f, 0.05f, 5f),
                    new Vector3(7f, 0.05f, -3f),
                    new Vector3(7f, 0.05f, 6f),
                    new Vector3(14f, 0.05f, -5f),
                    new Vector3(14f, 0.05f, 5f)
                };

            _pool.RegisterSceneBoundGroup(GroupTracers);
            _pool.RegisterSceneBoundGroup(GroupVfx);
            _pool.RegisterSceneBoundGroup(GroupBots);

            _pool.Prewarm(_tracerPrefab, 24, GroupTracers, maxSize: 64, PoolLimitMode.RecycleOldest);
            _pool.Prewarm(_impactVfxPrefab, 16, GroupVfx, maxSize: 40, PoolLimitMode.RecycleOldest);
            _pool.Prewarm(_botPrefab, 4, GroupBots, maxSize: 8, PoolLimitMode.Expand);

            ResetAllWeaponAmmo();
            EquipWeapon("rifle");
            _initialized = true;
        }

        public void ResetRoundEntities()
        {
            CancelActiveReload();

            for (int i = _activeTracers.Count - 1; i >= 0; i--)
                _pool.Despawn(_activeTracers[i]);
            _activeTracers.Clear();

            for (int i = _botBrains.Count - 1; i >= 0; i--)
            {
                if (_botBrains[i].Visual != null)
                    _pool.Despawn(_botBrains[i].Visual);
            }
            _botBrains.Clear();

            _state.PlayerHp.Value = 100;
            if (_state.PlayerArmor.Value < 50)
                _state.PlayerArmor.Value = 50;
            _state.PlayerScore.Value = 0;
            _state.BotScore.Value = 0;
            _spreadBloom = 0f;
            _recoilCurrent = Vector2.zero;
            _recoilTarget = Vector2.zero;
            _verticalVelocity = 0f;

            TeleportPlayer(_playerSpawnPos);
            _yaw = 0f;
            _pitch = 0f;
            ApplyCameraTransform();

            ResetAllWeaponAmmo();
            string weaponId = _currentWeapon != null ? _currentWeapon.Id : "rifle";
            EquipWeapon(weaponId);

            int botCount = Mathf.Min(4, _botSpawnPoints.Length);
            var botCompPrefab = _botPrefab.GetComponent<FpsBotVisual>();
            for (int i = 0; i < botCount; i++)
            {
                Vector3 spawnPos = _botSpawnPoints[i % _botSpawnPoints.Length];
                var vis = _pool.Spawn<FpsBotVisual>(botCompPrefab, spawnPos, Quaternion.Euler(0f, 180f, 0f), null, GroupBots);
                vis.BotName = BotCallsigns[i % BotCallsigns.Length];
                vis.BotIndex = i;
                vis.MaxHp = 100;
                vis.Hp = 100;
                vis.AmmoInMag = 24;
                vis.SpawnInvulnTimer = 1.5f;
                vis.RefreshHealthBar();

                var brain = new FpsBotBrain
                {
                    Visual = vis,
                    State = FpsBotState.Patrol,
                    FireCooldown = UnityEngine.Random.Range(0.7f, 1.4f),
                    LosCooldown = i * 0.03f,
                    MoveTarget = PickCoverPoint(spawnPos),
                    LastCheckPos = spawnPos,
                    StrafeDir = i % 2 == 0 ? 1f : -1f
                };
                _botBrains.Add(brain);
            }

            RebuildScoreboardRows();
            UpdateRadarSnapshot();
        }

        public void SetPaused(bool paused)
        {
            _state.IsPaused.Value = paused;
            _time.SetPaused(paused);
            UpdateCursorState();
        }

        public void ApplySettingsAndSave()
        {
            var s = _state.Settings;
            float master = Mathf.Clamp01(s.MasterVol);
            _audio.SetChannelVolume(AudioChannel.Sfx, Mathf.Clamp01(s.SfxVol * master));
            _audio.SetChannelVolume(AudioChannel.Ui, Mathf.Clamp01(s.SfxVol * master));
            _audio.SetChannelVolume(AudioChannel.Music, Mathf.Clamp01(s.MusicVol * master));

            if (_storage != null)
                _storage.SaveAsync("fps_settings", s, StorageOptions.Prefs()).Forget();
        }

        public void ResetCareer()
        {
            _state.Career = new FpsCareerSaveData();
            SaveCareerDirty();
            _autoSave.FlushAllImmediate();
            _state.PushKillFeed("[SYSTEM] Career statistics reset.");
        }

        public void UnscaledTick(float unscaledDt)
        {
            if (!_initialized) return;

            // Pause / Back key handling (P or Escape)
            if (Input.GetKeyDown(KeyCode.P) || Input.GetKeyDown(KeyCode.Escape))
            {
                HandlePauseOrBackKeyAsync().Forget();
            }

            // Buy Menu toggle (B) when not paused
            if (!_state.IsPaused.Value && Input.GetKeyDown(KeyCode.B))
            {
                ToggleBuyMenuAsync().Forget();
            }

            // Hold Tab for Scoreboard
            if (!_state.IsPaused.Value && _ui != null)
            {
                bool tabHeld = Input.GetKey(KeyCode.Tab);
                if (tabHeld && !_scoreboardShownByTab)
                {
                    _scoreboardShownByTab = true;
                    _state.IsScoreboardOpen.Value = true;
                    RebuildScoreboardRows();
                    _ui.Open<FpsScoreboardView>();
                }
                else if (!tabHeld && _scoreboardShownByTab)
                {
                    _scoreboardShownByTab = false;
                    _state.IsScoreboardOpen.Value = false;
                    _ui.Close<FpsScoreboardView>();
                }
            }

            UpdateCursorState();
        }

        public void Tick(float dt)
        {
            if (_playerRig == null || _fpsCamera == null) return;

            UpdateTracers(dt);

            bool modalOpen = _state.IsPaused.Value || _state.IsBuyMenuOpen.Value;
            if (!modalOpen)
            {
                HandlePlayerMovementAndLook(dt);
                HandleWeaponActions(dt);
            }
            else if (_viewmodelRig != null)
            {
                _viewmodelRig.TickRig(dt, 0f, true, false, _state.IsReloading.Value, _state.ReloadProgress.Value);
            }

            if (_combatEnabled)
                UpdateBots(dt);
            else
                TickBotVisualsOnly(dt);

            UpdateRadarSnapshot();
        }

        private async UniTaskVoid HandlePauseOrBackKeyAsync()
        {
            if (_ui == null)
            {
                SetPaused(!_state.IsPaused.Value);
                return;
            }

            // If Buy Menu is open, GoBackAsync closes it first via IBackHandler
            if (_state.IsBuyMenuOpen.Value)
            {
                await _ui.GoBackAsync();
                return;
            }

            if (_state.IsPaused.Value)
            {
                await _ui.GoBackAsync();
            }
            else
            {
                SetPaused(true);
                await _ui.OpenAsync<FpsPauseSettingsView>();
            }
        }

        private async UniTaskVoid ToggleBuyMenuAsync()
        {
            if (_ui == null) return;

            if (_state.IsBuyMenuOpen.Value)
            {
                _state.IsBuyMenuOpen.Value = false;
                await _ui.CloseAsync<FpsBuyMenuView>();
            }
            else
            {
                _state.IsBuyMenuOpen.Value = true;
                await _ui.OpenAsync<FpsBuyMenuView>();
            }
            UpdateCursorState();
        }

        public void NotifyBuyMenuClosed()
        {
            _state.IsBuyMenuOpen.Value = false;
            UpdateCursorState();
        }

        public void NotifyPauseClosed()
        {
            SetPaused(false);
        }

        private void UpdateCursorState()
        {
            bool unlock = _state.IsPaused.Value || _state.IsBuyMenuOpen.Value;
            if (unlock)
            {
                if (Cursor.lockState != CursorLockMode.None)
                    Cursor.lockState = CursorLockMode.None;
                if (!Cursor.visible)
                    Cursor.visible = true;
            }
            else if (_combatEnabled && Input.GetMouseButtonDown(0) && Cursor.lockState != CursorLockMode.Locked)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
        }

        private void HandlePlayerMovementAndLook(float dt)
        {
            // ADS right click
            _isAds = Input.GetMouseButton(1) && !_state.IsReloading.Value;
            float targetFov = _isAds && _currentWeapon != null ? _currentWeapon.AdsFov : HipFov;
            _fpsCamera.fieldOfView = Mathf.Lerp(_fpsCamera.fieldOfView, targetFov, 1f - Mathf.Exp(-14f * dt));

            // Mouse look (active when cursor locked OR holding RMB)
            float sens = Mathf.Clamp(_state.Settings.MouseSensitivity, 0.2f, 6f);
            if (_isAds) sens *= (_currentWeapon != null && _currentWeapon.Id == "sniper") ? 0.42f : 0.65f;

            if (Cursor.lockState == CursorLockMode.Locked || Input.GetMouseButton(1))
            {
                float mx = Input.GetAxis("Mouse X") * sens;
                float my = Input.GetAxis("Mouse Y") * sens;
                _yaw += mx;

                // Pull-down recoil compensation
                if (my < 0f && _recoilTarget.y > 0f)
                {
                    float comp = Mathf.Min(_recoilTarget.y, -my);
                    _recoilTarget.y -= comp;
                }

                _pitch = Mathf.Clamp(_pitch - my, -85f, 85f);
            }

            // Recoil spring & exponential recovery
            _sinceLastShot += dt;
            if (_sinceLastShot > 0.06f)
            {
                float recovery = Mathf.Exp(-9.5f * dt);
                _recoilTarget *= recovery;
            }
            float snap = 1f - Mathf.Exp(-18f * dt);
            _recoilCurrent = Vector2.Lerp(_recoilCurrent, _recoilTarget, snap);

            ApplyCameraTransform();

            // Crouch toggle / hold (C or LeftControl)
            bool wantsCrouch = Input.GetKey(KeyCode.C) || Input.GetKey(KeyCode.LeftControl);
            if (wantsCrouch)
            {
                _isCrouching = true;
            }
            else if (_isCrouching && CanStandUp())
            {
                _isCrouching = false;
            }

            float targetH = _isCrouching ? CrouchHeight : StandingHeight;
            float targetEye = _isCrouching ? CrouchEyeY : StandingEyeY;
            _currentHeight = Mathf.Lerp(_currentHeight, targetH, 1f - Mathf.Exp(-14f * dt));
            _currentEyeHeight = Mathf.Lerp(_currentEyeHeight, targetEye, 1f - Mathf.Exp(-14f * dt));

            if (_charController != null)
            {
                _charController.height = _currentHeight;
                _charController.center = new Vector3(0f, _currentHeight * 0.5f, 0f);
            }
            _fpsCamera.transform.localPosition = new Vector3(0f, _currentEyeHeight, 0f);

            // WASD + Sprint + Jump with CharacterController
            float h = Input.GetAxisRaw("Horizontal");
            float v = Input.GetAxisRaw("Vertical");
            bool isSprinting = Input.GetKey(KeyCode.LeftShift) && v > 0.1f && !_isCrouching && !_isAds && !_state.IsReloading.Value;

            float speed = _isCrouching ? 3.4f : (_isAds ? 3.8f : (isSprinting ? 8.6f : 6.0f));
            Vector3 flatForward = new Vector3(_playerRig.forward.x, 0f, _playerRig.forward.z).normalized;
            Vector3 flatRight = new Vector3(_playerRig.right.x, 0f, _playerRig.right.z).normalized;
            Vector3 moveDir = (flatRight * h + flatForward * v);
            if (moveDir.sqrMagnitude > 1f) moveDir.Normalize();
            Vector3 horizVel = moveDir * speed;

            bool grounded = _charController != null ? _charController.isGrounded : _playerRig.position.y <= 0.15f;
            if (grounded)
            {
                _coyoteTimer = 0.09f;
                if (_verticalVelocity < 0f) _verticalVelocity = -2.2f;
            }
            else
            {
                _coyoteTimer = Mathf.Max(0f, _coyoteTimer - dt);
                _verticalVelocity += Gravity * dt;
            }

            if (Input.GetKeyDown(KeyCode.Space) && _coyoteTimer > 0f && !_isCrouching)
            {
                _verticalVelocity = JumpVelocity;
                _coyoteTimer = 0f;
            }

            Vector3 displacement = new Vector3(horizVel.x, _verticalVelocity, horizVel.z) * dt;
            if (_charController != null && _charController.enabled)
            {
                _charController.Move(displacement);
                Vector3 pos = _playerRig.position;
                if (pos.x < -20.5f || pos.x > 20.5f || pos.z < -16.5f || pos.z > 16.5f || pos.y < -2f)
                {
                    pos.x = Mathf.Clamp(pos.x, -20.5f, 20.5f);
                    pos.z = Mathf.Clamp(pos.z, -16.5f, 16.5f);
                    if (pos.y < -2f) pos.y = 0.2f;
                    TeleportPlayer(pos);
                }
            }
            else
            {
                Vector3 next = _playerRig.position + displacement;
                next.x = Mathf.Clamp(next.x, -20.5f, 20.5f);
                next.z = Mathf.Clamp(next.z, -16.5f, 16.5f);
                next.y = Mathf.Max(0.1f, next.y);
                _playerRig.position = next;
            }

            // Dynamic spread calculation
            _spreadBloom = Mathf.Max(0f, _spreadBloom - 4.8f * dt);
            float baseSpread = _currentWeapon != null ? (_isAds ? _currentWeapon.AdsSpreadDegrees : _currentWeapon.SpreadDegrees) : 1.5f;
            float movePenalty = (horizVel.magnitude / 6.0f) * (_isAds ? 0.45f : 1.35f);
            float airPenalty = grounded ? 0f : 2.6f;
            float crouchBonus = _isCrouching ? 0.72f : 1.0f;
            float totalSpread = Mathf.Clamp((baseSpread + movePenalty + airPenalty + _spreadBloom) * crouchBonus, 0.05f, 10f);
            _state.CrosshairSpread.Value = totalSpread;

            if (_viewmodelRig != null)
            {
                _viewmodelRig.TickRig(dt, horizVel.magnitude, grounded, _isAds, _state.IsReloading.Value, _state.ReloadProgress.Value);
            }
        }

        private bool CanStandUp()
        {
            if (_playerRig == null) return true;
            Vector3 origin = _playerRig.position + Vector3.up * CrouchHeight;
            int hits = Physics.SphereCastNonAlloc(origin, 0.35f, Vector3.up, _ceilingBuffer, StandingHeight - CrouchHeight + 0.1f, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits; i++)
            {
                if (_ceilingBuffer[i].collider != null && !_ceilingBuffer[i].collider.transform.IsChildOf(_playerRig))
                    return false;
            }
            return true;
        }

        private void ApplyCameraTransform()
        {
            if (_playerRig == null || _fpsCamera == null) return;
            float totalYaw = _yaw + _recoilCurrent.x;
            float totalPitch = Mathf.Clamp(_pitch - _recoilCurrent.y, -85f, 85f);
            _playerRig.rotation = Quaternion.Euler(0f, totalYaw, 0f);
            _fpsCamera.transform.localRotation = Quaternion.Euler(totalPitch, 0f, 0f);
        }

        private void TeleportPlayer(Vector3 pos)
        {
            if (_playerRig == null) return;
            if (_charController != null)
            {
                bool wasEnabled = _charController.enabled;
                _charController.enabled = false;
                _playerRig.position = pos;
                _charController.enabled = wasEnabled;
            }
            else
            {
                _playerRig.position = pos;
            }
        }

        private void SpawnTracer(Vector3 start, Vector3 end, Color color)
        {
            if (_tracerPrefab == null) return;
            var prefabComp = _tracerPrefab.GetComponent<FpsTracerVisual>();
            if (prefabComp == null) return;

            var tracer = _pool.Spawn<FpsTracerVisual>(prefabComp, start, Quaternion.identity, null, GroupTracers, 64, PoolLimitMode.RecycleOldest);
            if (tracer == null) return;

            tracer.Configure(start, end, color, 0.09f);
            if (!_activeTracers.Contains(tracer))
                _activeTracers.Add(tracer);
        }

        private void UpdateTracers(float dt)
        {
            for (int i = _activeTracers.Count - 1; i >= 0; i--)
            {
                var tr = _activeTracers[i];
                if (tr == null || !tr.gameObject.activeInHierarchy)
                {
                    _activeTracers.RemoveAt(i);
                    continue;
                }

                tr.TickVisual(dt);
                if (tr.IsExpired)
                {
                    _activeTracers.RemoveAt(i);
                    _pool.Despawn(tr);
                }
            }
        }

        private void SpawnImpact(Vector3 pos, Vector3 normal)
        {
            if (_impactVfxPrefab == null) return;
            Quaternion rot = normal.sqrMagnitude > 0.001f ? Quaternion.LookRotation(normal) : Quaternion.identity;
            var fx = _pool.Spawn(_impactVfxPrefab, pos + normal * 0.02f, rot, null, GroupVfx, 40, PoolLimitMode.RecycleOldest);
            if (fx != null)
                _pool.DespawnAfter(fx, 0.45f);
        }

        private void SortHitsByDistance(int count)
        {
            for (int i = 1; i < count; i++)
            {
                var key = _rayBuffer[i];
                int j = i - 1;
                while (j >= 0 && _rayBuffer[j].distance > key.distance)
                {
                    _rayBuffer[j + 1] = _rayBuffer[j];
                    j--;
                }
                _rayBuffer[j + 1] = key;
            }
        }

        private static Vector3 ComputeSpreadDirection(Vector3 forward, Vector3 right, Vector3 up, float spreadDeg)
        {
            if (spreadDeg <= 0.01f) return forward;
            float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            float radius = Mathf.Tan(spreadDeg * Mathf.Deg2Rad) * Mathf.Sqrt(UnityEngine.Random.value);
            return (forward + right * (Mathf.Cos(angle) * radius) + up * (Mathf.Sin(angle) * radius)).normalized;
        }

        private void RebuildScoreboardRows()
        {
            var rows = new List<FpsScoreboardRow>(1 + _botBrains.Count)
            {
                new FpsScoreboardRow(
                    "YOU (Vanguard)",
                    true,
                    _state.PlayerScore.Value,
                    _state.BotScore.Value,
                    _state.PlayerScore.Value * 100 + _state.Career.TotalHeadshots * 25,
                    _state.PlayerHp.Value > 0)
            };

            for (int i = 0; i < _botBrains.Count; i++)
            {
                var b = _botBrains[i];
                rows.Add(new FpsScoreboardRow(
                    b.Visual != null ? b.Visual.BotName : $"Bot-{i + 1}",
                    false,
                    b.Kills,
                    b.Deaths,
                    b.Score,
                    b.State != FpsBotState.Respawn));
            }

            _state.ScoreboardRows.ReplaceAll(rows);
        }

        private void UpdateRadarSnapshot()
        {
            if (_playerRig != null)
            {
                _state.PlayerWorldPos = _playerRig.position;
                _state.PlayerYawDeg = _yaw;
            }

            int count = Mathf.Min(_botBrains.Count, FpsMatchState.MaxRadarBots);
            _state.ActiveBotCount = count;
            for (int i = 0; i < count; i++)
            {
                var b = _botBrains[i];
                bool alive = b.Visual != null && b.State != FpsBotState.Respawn && b.Visual.Hp > 0;
                _state.BotAliveFlags[i] = alive;
                if (b.Visual != null)
                    _state.BotWorldPositions[i] = b.Visual.transform.position;
            }
        }

        private void PlayUiClick()
        {
            _audio.Play("sfx_ui_click", AudioPlayOptions.DefaultUi);
        }

        public void SaveCareerDirty()
        {
            _autoSave.MarkDirty("fps_career", () => _state.Career, StorageOptions.Secure("FPS_Career"), debounceSeconds: 1.5f);
        }

        public void Dispose()
        {
            CancelActiveReload();
            _activeTracers.Clear();
            _botBrains.Clear();
            _ammoByWeapon.Clear();
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
    }
}
