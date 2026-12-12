using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Assets;
using GameCore.Audio;
using GameCore.Kernel;
using GameCore.Pooling;
using GameCore.Scene;
using GameCore.Storage;
using GameCore.UI;
using UnityEngine;
using UnityEngine.EventSystems;

namespace GameCore.Demo.FPSArena
{
    /// <summary>
    /// Studio Composition Root for Demo 1: Tactical FPS Arena.
    /// Works BOTH when wired with real Editor-generated Prefabs/Catalogs/Scene AND dynamically in PlayMode tests via runtime fallback.
    /// </summary>
    public sealed class FpsArenaDemoBootstrapper : AppBootstrapper
    {
        [Header("Real Asset Catalogs (Optional - Fallback Created at Runtime)")]
        [SerializeField] private AudioLibrarySO _audioLibrary;
        [SerializeField] private UICatalogSO _uiCatalog;
        [SerializeField] private PoolCatalogSO _poolCatalog;

        [Header("Pooled Prefabs")]
        [SerializeField] private GameObject _tracerPrefab;
        [SerializeField] private GameObject _impactVfxPrefab;
        [SerializeField] private GameObject _botPrefab;

        [Header("Scene Rig & Tactical Points")]
        [SerializeField] private Transform _arenaRoot;
        [SerializeField] private Transform _playerSpawn;
        [SerializeField] private Transform _playerRig;
        [SerializeField] private Camera _fpsCamera;
        [SerializeField] private FpsWeaponViewmodelRig _viewmodelRig;
        [SerializeField] private Transform[] _botSpawns;
        [SerializeField] private Transform[] _coverPoints;

        private readonly List<Object> _runtimeCreatedObjects = new(16);
        private IAutoSaveService _autoSave;

        protected override void ConfigureRoot(ServiceContainer container)
        {
            // Fallback core installers only when GameCoreRoot isn't attached in the Scene
            if (GetComponentInChildren<GameCoreRoot>() == null)
            {
                IUIViewCatalog effectiveUiCatalog = _uiCatalog != null ? (IUIViewCatalog)_uiCatalog : CreateFallbackUiCatalog();
                AudioLibrarySO effectiveAudio = _audioLibrary != null ? _audioLibrary : CreateFallbackAudioLibrary();
                container
                    .Install(new AssetsModuleInstaller(useAddressables: false))
                    .Install(new PoolingModuleInstaller(_poolCatalog))
                    .Install(new StorageModuleInstaller(encryptionPassphrase: "fps-demo-key"))
                    .Install(new SceneModuleInstaller(useAddressables: false))
                    .Install(new UIModuleInstaller(effectiveUiCatalog, UIRootConfig.LandscapeOverlay, GameCoreRoot.ResolveTransition(new InstantUITransition())))
                    .Install(new AudioModuleInstaller(effectiveAudio, initialPoolSize: 16));
            }

            // 1-line auto-wired registration (zero 9-parameter lambda boilerplate!)
            container.Register<IConfigRepository<string, WeaponConfig>, WeaponConfigRepository>();
            container.Register<FpsMatchState>();
            container.Register<FpsCombatSystem>();
            container.Register<IStateMachine, AsyncStateMachine>();
        }

        protected override async UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)
        {
            var state = Core.Get<FpsMatchState>();
            var combat = Core.Get<FpsCombatSystem>();
            var fsm = Core.Get<IStateMachine>();
            _autoSave = Core.AutoSave;

            OnPauseChanged += HandlePauseFlush;
            OnQuitting += HandleQuitFlush;
            EnsureEventSystem();

            // 1-line auto-wired FSM states & MVP presenters
            fsm.AddState(Core.Create<FpsWarmupState>());
            fsm.AddState(Core.Create<FpsCombatRoundState>());
            fsm.AddState(Core.Create<FpsRoundEndState>());

            Core.UI.BindPresenter<FpsHudView, FpsHudPresenter>();
            Core.UI.BindPresenter<FpsPauseSettingsView, FpsPauseSettingsPresenter>();
            Core.UI.BindPresenter<FpsBuyMenuView, FpsBuyMenuPresenter>();
            Core.UI.BindPresenter<FpsScoreboardView, FpsScoreboardPresenter>();

            var pipeline = new AsyncBootPipeline(Core.Events, Core.Log)
                .AddStep("LoadCareerAndSettings", async (_, token) =>
                {
                    state.Career = await Core.Storage.LoadAsync("fps_career", new FpsCareerSaveData(), StorageOptions.Secure("FPS_Career"), token);
                    state.Settings = await Core.Storage.LoadAsync("fps_settings", new FpsSettingsData(), StorageOptions.Prefs(), token);
                    combat.ApplySettingsAndSave();
                }, weight: 0.45f)
                .AddStep("InitializeArenaAndPools", (_, _) =>
                {
                    SetupOrBuildArena(combat);
                    return UniTask.CompletedTask;
                }, weight: 0.55f);

            await pipeline.RunAsync(ct: ct);

            // Start tactical arena BGM & enter Warmup state
            Core.Audio.PlayMusic("bgm_fps_arena", crossFadeSeconds: 0.8f, volume: state.Settings.MusicVol);
            await Core.UI.OpenAsync<FpsHudView>(ct: ct);
            await fsm.ChangeStateAsync<FpsWarmupState>(ct);
        }

        private void HandlePauseFlush(bool paused)
        {
            if (paused) _autoSave?.FlushAllImmediate();
        }

        private void HandleQuitFlush() => _autoSave?.FlushAllImmediate();

        private void EnsureEventSystem()
        {
            if (FindFirstObjectByType<EventSystem>() != null) return;
            var esGo = new GameObject("EventSystem");
            esGo.AddComponent<EventSystem>();
            esGo.AddComponent<StandaloneInputModule>();
            _runtimeCreatedObjects.Add(esGo);
        }

        private void SetupOrBuildArena(FpsCombatSystem combat)
        {
            if (_arenaRoot == null)
                BuildFallbackArenaEnvironment();

            if (_playerRig == null || _fpsCamera == null)
                BuildFallbackPlayerRig();

            if (_tracerPrefab == null) _tracerPrefab = CreateFallbackTracerPrefab();
            if (_impactVfxPrefab == null) _impactVfxPrefab = CreateFallbackImpactPrefab();
            if (_botPrefab == null) _botPrefab = CreateFallbackBotPrefab();

            Vector3 playerSpawnPos = _playerSpawn != null ? _playerSpawn.position : new Vector3(0f, 0.1f, -14f);
            Vector3[] botSpawns = ExtractPositions(_botSpawns);
            Vector3[] covers = ExtractPositions(_coverPoints);

            combat.SetupRuntimeScene(
                _playerRig,
                _fpsCamera,
                _viewmodelRig,
                _tracerPrefab,
                _impactVfxPrefab,
                _botPrefab,
                playerSpawnPos,
                botSpawns,
                covers);
        }

        private static Vector3[] ExtractPositions(Transform[] transforms)
        {
            if (transforms == null || transforms.Length == 0) return null;
            var list = new List<Vector3>(transforms.Length);
            for (int i = 0; i < transforms.Length; i++)
            {
                if (transforms[i] != null)
                    list.Add(transforms[i].position);
            }
            return list.Count > 0 ? list.ToArray() : null;
        }

        // ===========================
        // RUNTIME FALLBACKS (for PlayMode Tests / Blank Scenes)
        // ===========================
        private void BuildFallbackArenaEnvironment()
        {
            var rootGo = new GameObject("Fallback_ArenaRoot");
            _arenaRoot = rootGo.transform;
            _runtimeCreatedObjects.Add(rootGo);

            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "ArenaFloor";
            floor.transform.SetParent(_arenaRoot, false);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(44f, 1f, 36f);
            floor.GetComponent<Renderer>().material.color = new Color(0.24f, 0.27f, 0.31f);

            Vector3[] coverBoxes =
            {
                new(-10f, 1.1f, 0f), new(10f, 1.1f, 0f), new(0f, 1.4f, 0f),
                new(-6f, 0.6f, -6f), new(6f, 0.6f, -6f), new(-6f, 0.6f, 6f), new(6f, 0.6f, 6f)
            };
            for (int i = 0; i < coverBoxes.Length; i++)
            {
                var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
                box.name = $"FallbackCover_{i}";
                box.transform.SetParent(_arenaRoot, false);
                box.transform.position = coverBoxes[i];
                box.transform.localScale = new Vector3(2.8f, coverBoxes[i].y * 2f, 2.2f);
                box.GetComponent<Renderer>().material.color = new Color(0.55f, 0.42f, 0.25f);
            }

            if (FindFirstObjectByType<Light>() == null)
            {
                var lightGo = new GameObject("DirectionalLight");
                lightGo.transform.SetParent(_arenaRoot, false);
                var l = lightGo.AddComponent<Light>();
                l.type = LightType.Directional;
                l.intensity = 1.25f;
                lightGo.transform.rotation = Quaternion.Euler(45f, -35f, 0f);
            }
        }

        private void BuildFallbackPlayerRig()
        {
            var rigGo = new GameObject("FPS_PlayerRig");
            rigGo.transform.position = new Vector3(0f, 0.1f, -14f);
            var cc = rigGo.AddComponent<CharacterController>();
            cc.height = 1.8f;
            cc.radius = 0.42f;
            cc.center = new Vector3(0f, 0.9f, 0f);
            _playerRig = rigGo.transform;
            _runtimeCreatedObjects.Add(rigGo);

            _fpsCamera = Camera.main;
            if (_fpsCamera == null)
            {
                var camGo = new GameObject("FPSCamera");
                _fpsCamera = camGo.AddComponent<Camera>();
                camGo.AddComponent<AudioListener>();
                camGo.tag = "MainCamera";
            }
            _fpsCamera.fieldOfView = 70f;
            _fpsCamera.nearClipPlane = 0.08f;
            _fpsCamera.transform.SetParent(_playerRig, false);
            _fpsCamera.transform.localPosition = new Vector3(0f, 1.62f, 0f);

            // Runtime weapon viewmodel rig
            var vmGo = new GameObject("WeaponViewmodelRig");
            vmGo.transform.SetParent(_fpsCamera.transform, false);
            _viewmodelRig = vmGo.AddComponent<FpsWeaponViewmodelRig>();

            var pivot = new GameObject("WeaponPivot").transform;
            pivot.SetParent(vmGo.transform, false);
            pivot.localPosition = new Vector3(0.24f, -0.22f, 0.44f);

            var body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.name = "Receiver";
            body.transform.SetParent(pivot, false);
            body.transform.localScale = new Vector3(0.08f, 0.1f, 0.36f);
            Destroy(body.GetComponent<Collider>());
            body.GetComponent<Renderer>().material.color = new Color(0.16f, 0.19f, 0.23f);

            var barrel = GameObject.CreatePrimitive(PrimitiveType.Cube);
            barrel.name = "Barrel";
            barrel.transform.SetParent(pivot, false);
            barrel.transform.localPosition = new Vector3(0f, 0.02f, 0.34f);
            barrel.transform.localScale = new Vector3(0.048f, 0.048f, 0.48f);
            Destroy(barrel.GetComponent<Collider>());
            barrel.GetComponent<Renderer>().material.color = new Color(0.22f, 0.25f, 0.3f);

            var scope = GameObject.CreatePrimitive(PrimitiveType.Cube);
            scope.name = "Scope";
            scope.transform.SetParent(pivot, false);
            scope.transform.localPosition = new Vector3(0f, 0.085f, 0.02f);
            scope.transform.localScale = new Vector3(0.045f, 0.045f, 0.18f);
            Destroy(scope.GetComponent<Collider>());
            scope.GetComponent<Renderer>().material.color = new Color(0.12f, 0.14f, 0.18f);

            var muzzle = new GameObject("MuzzlePoint").transform;
            muzzle.SetParent(pivot, false);
            muzzle.localPosition = new Vector3(0f, 0.02f, 0.62f);

            var flashLight = muzzle.gameObject.AddComponent<Light>();
            flashLight.type = LightType.Point;
            flashLight.color = new Color(1f, 0.78f, 0.32f);
            flashLight.range = 6f;
            flashLight.intensity = 2.8f;
            flashLight.enabled = false;

            _viewmodelRig.BindParts(pivot, muzzle, flashLight, null, barrel.transform, scope.transform, body.GetComponent<Renderer>());
        }

        private GameObject CreateFallbackTracerPrefab()
        {
            var go = new GameObject("Template_FpsTracer");
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.startWidth = 0.04f;
            lr.endWidth = 0.015f;
            lr.positionCount = 2;
            var shader = Shader.Find("Sprites/Default");
            if (shader != null) lr.material = new Material(shader);
            var tr = go.AddComponent<FpsTracerVisual>();
            tr.EnsureLineRenderer();
            go.SetActive(false);
            _runtimeCreatedObjects.Add(go);
            return go;
        }

        private GameObject CreateFallbackImpactPrefab()
        {
            var go = new GameObject("Template_FpsImpact");
            go.SetActive(false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.duration = 0.35f;
            main.startLifetime = 0.25f;
            main.startSpeed = 5f;
            main.startSize = 0.14f;
            main.startColor = new Color(1f, 0.7f, 0.2f);
            var emission = ps.emission;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 10) });
            go.AddComponent<FpsImpactVfxVisual>();
            go.SetActive(false);
            _runtimeCreatedObjects.Add(go);
            return go;
        }

        private GameObject CreateFallbackBotPrefab()
        {
            var root = new GameObject("Template_FpsBot");
            var visualRoot = new GameObject("VisualRoot");
            visualRoot.transform.SetParent(root.transform, false);

            var torso = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            torso.name = "Body";
            torso.transform.SetParent(visualRoot.transform, false);
            torso.transform.localPosition = new Vector3(0f, 0.85f, 0f);
            torso.transform.localScale = new Vector3(0.62f, 0.72f, 0.52f);
            torso.GetComponent<Renderer>().material.color = new Color(0.82f, 0.2f, 0.24f);
            var bodyHitbox = torso.AddComponent<FpsHitbox>();
            bodyHitbox.IsHead = false;

            var head = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            head.name = "Head";
            head.transform.SetParent(visualRoot.transform, false);
            head.transform.localPosition = new Vector3(0f, 1.62f, 0f);
            head.transform.localScale = Vector3.one * 0.38f;
            head.GetComponent<Renderer>().material.color = new Color(1f, 0.82f, 0.2f);
            var headHitbox = head.AddComponent<FpsHitbox>();
            headHitbox.IsHead = true;

            var muzzle = new GameObject("MuzzlePoint").transform;
            muzzle.SetParent(visualRoot.transform, false);
            muzzle.localPosition = new Vector3(0.28f, 1.25f, 0.55f);

            var bot = root.AddComponent<FpsBotVisual>();
            bot.BindReferences(muzzle, null, null, null, null, null, torso.GetComponent<Renderer>(), head.GetComponent<Renderer>(), visualRoot);
            root.SetActive(false);
            _runtimeCreatedObjects.Add(root);
            return root;
        }

        private IUIViewCatalog CreateFallbackUiCatalog()
        {
            var hudGo = new GameObject("FpsHudView_Template");
            var hudView = hudGo.AddComponent<FpsHudView>();
            hudView.BuildProceduralLayout();
            hudGo.SetActive(false);
            _runtimeCreatedObjects.Add(hudGo);

            var pauseGo = new GameObject("FpsPauseView_Template");
            var pauseView = pauseGo.AddComponent<FpsPauseSettingsView>();
            pauseView.BuildProceduralLayout();
            pauseGo.SetActive(false);
            _runtimeCreatedObjects.Add(pauseGo);

            var buyGo = new GameObject("FpsBuyView_Template");
            var buyView = buyGo.AddComponent<FpsBuyMenuView>();
            buyView.BuildProceduralLayout();
            buyGo.SetActive(false);
            _runtimeCreatedObjects.Add(buyGo);

            var scoreGo = new GameObject("FpsScoreboardView_Template");
            var scoreView = scoreGo.AddComponent<FpsScoreboardView>();
            scoreView.BuildProceduralLayout();
            scoreGo.SetActive(false);
            _runtimeCreatedObjects.Add(scoreGo);

            return new DictionaryUIViewCatalog()
                .MapPrefab(hudView)
                .MapPrefab(pauseView)
                .MapPrefab(buyView)
                .MapPrefab(scoreView);
        }

        private AudioLibrarySO CreateFallbackAudioLibrary()
        {
            var lib = ScriptableObject.CreateInstance<AudioLibrarySO>();
            _runtimeCreatedObjects.Add(lib);

            var shotClip = CreateNoiseBurstClip("FallbackShot", 0.12f, 1.0f);
            var dingClip = CreateToneClip("FallbackDing", 0.14f, 1180f);
            var bgmClip = CreateToneClip("FallbackBgm", 0.5f, 110f, 0.05f);
            _runtimeCreatedObjects.Add(shotClip);
            _runtimeCreatedObjects.Add(dingClip);
            _runtimeCreatedObjects.Add(bgmClip);

            string[] shotIds = { "sfx_fps_rifle", "sfx_fps_smg", "sfx_fps_sniper", "sfx_fps_shotgun", "sfx_fps_reload", "fps_shot" };
            for (int i = 0; i < shotIds.Length; i++)
            {
                lib.Entries.Add(new AudioClipEntry
                {
                    Id = shotIds[i],
                    DirectClip = shotClip,
                    Channel = AudioChannel.Sfx,
                    DefaultVolume = 0.45f,
                    CooldownSeconds = 0.03f,
                    MaxPolyphony = 6,
                    PitchVariance = 0.08f
                });
            }

            lib.Entries.Add(new AudioClipEntry { Id = "sfx_fps_hitmarker", DirectClip = dingClip, Channel = AudioChannel.Ui, DefaultVolume = 0.5f, Pitch = 0.85f });
            lib.Entries.Add(new AudioClipEntry { Id = "sfx_fps_headshot", DirectClip = dingClip, Channel = AudioChannel.Ui, DefaultVolume = 0.7f, Pitch = 1.35f });
            lib.Entries.Add(new AudioClipEntry { Id = "sfx_ui_click", DirectClip = dingClip, Channel = AudioChannel.Ui, DefaultVolume = 0.4f, Pitch = 1.0f });
            lib.Entries.Add(new AudioClipEntry { Id = "bgm_fps_arena", DirectClip = bgmClip, Channel = AudioChannel.Music, DefaultVolume = 0.3f, Loop = true });
            return lib;
        }

        private static AudioClip CreateNoiseBurstClip(string clipName, float duration, float gain)
        {
            int sampleRate = 22050;
            int samples = Mathf.CeilToInt(sampleRate * duration);
            var data = new float[samples];
            var rng = new System.Random(42);
            for (int i = 0; i < samples; i++)
            {
                float env = 1f - (float)i / samples;
                data[i] = (float)(rng.NextDouble() * 2.0 - 1.0) * env * env * 0.4f * gain;
            }
            var clip = AudioClip.Create(clipName, samples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip CreateToneClip(string clipName, float duration, float freq, float gain = 0.25f)
        {
            int sampleRate = 22050;
            int samples = Mathf.CeilToInt(sampleRate * duration);
            var data = new float[samples];
            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / sampleRate;
                float env = 1f - (float)i / samples;
                data[i] = Mathf.Sin(t * freq * Mathf.PI * 2f) * env * gain;
            }
            var clip = AudioClip.Create(clipName, samples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        protected override void OnDestroy()
        {
            OnPauseChanged -= HandlePauseFlush;
            OnQuitting -= HandleQuitFlush;

            for (int i = 0; i < _runtimeCreatedObjects.Count; i++)
            {
                if (_runtimeCreatedObjects[i] != null)
                    Destroy(_runtimeCreatedObjects[i]);
            }
            _runtimeCreatedObjects.Clear();

            base.OnDestroy();
        }
    }
}
