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

namespace GameCore.Demo.SurvivorIO
{
    /// <summary>
    /// Production Composition Root for Demo 2: Survivor.io Roguelite.
    /// Works both with full Editor-authored Prefabs/Catalogs/Scene AND dynamically in empty PlayMode test scenes.
    /// </summary>
    public sealed class SurvivorDemoBootstrapper : AppBootstrapper
    {
        [Header("Catalogs & Libraries")]
        [SerializeField] private AudioLibrarySO _audioLibrary;
        [SerializeField] private UICatalogSO _uiCatalog;
        [SerializeField] private PoolCatalogSO _poolCatalog;

        [Header("Scene Rig References")]
        [SerializeField] private Transform _arenaRoot;
        [SerializeField] private Transform _playerRig;
        [SerializeField] private Camera _topDownCamera;

        [Header("Gameplay Prefabs")]
        [SerializeField] private SurvivorEnemyVisual _enemyPrefab;
        [SerializeField] private SurvivorBulletVisual _bulletPrefab;
        [SerializeField] private SurvivorBulletVisual _enemyOrbPrefab;
        [SerializeField] private SurvivorSawbladeVisual _sawbladePrefab;
        [SerializeField] private SurvivorTransientVfxVisual _lightningBeamPrefab;
        [SerializeField] private SurvivorBulletVisual _fireballPrefab;
        [SerializeField] private SurvivorBossTelegraphVisual _bossTelegraphPrefab;
        [SerializeField] private SurvivorXpGemVisual _xpGemPrefab;
        [SerializeField] private SurvivorPickupVisual _pickupOrbPrefab;
        [SerializeField] private GameObject _hitBurstVfxPrefab;

        private readonly List<GameObject> _runtimeCreatedObjects = new(16);
        private AudioLibrarySO _runtimeAudioLib;

        protected override void ConfigureRoot(ServiceContainer container)
        {
            // Register v1 -> v2 Save Migrator before StorageService resolves ISaveMigrator collection
            container.RegisterCollectionItem<ISaveMigrator>(_ => new SurvivorMetaV1ToV2Migrator());

            // Fallback core installers only when GameCoreRoot isn't attached in the Scene
            if (GetComponentInChildren<GameCoreRoot>() == null)
            {
                IUIViewCatalog uiCatalog = _uiCatalog != null ? (IUIViewCatalog)_uiCatalog : CreateFallbackUiCatalog();
                AudioLibrarySO audioLib = _audioLibrary != null ? _audioLibrary : (_runtimeAudioLib = CreateProceduralAudioLibrary());
                container
                    .Install(new AssetsModuleInstaller(useAddressables: false))
                    .Install(new PoolingModuleInstaller(_poolCatalog))
                    .Install(new StorageModuleInstaller(encryptionPassphrase: "survivor-demo-key"))
                    .Install(new SceneModuleInstaller(useAddressables: false))
                    .Install(new UIModuleInstaller(uiCatalog, UIRootConfig.LandscapeOverlay, GameCoreRoot.ResolveTransition(new CanvasGroupFadeTransition(0.12f))))
                    .Install(new AudioModuleInstaller(audioLib));
            }

            // 1-line auto-wired registration (zero 9-parameter lambda boilerplate!)
            container.Register<IConfigRepository<string, UpgradeConfig>, UpgradeConfigRepository>();
            container.Register<SurvivorRunState>();
            container.Register<SurvivorPauseCoordinator>();
            container.Register<SurvivorSimulationSystem>();
        }

        protected override async UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)
        {
            EnsureEventSystem();

            var state = Core.Get<SurvivorRunState>();
            var sim = Core.Get<SurvivorSimulationSystem>();

            // 1-line auto-wired MVP presenters
            Core.UI.BindPresenter<SurvivorHudView, SurvivorHudPresenter>();
            Core.UI.BindPresenter<SurvivorUpgradePopupView, SurvivorUpgradePopupPresenter>();
            Core.UI.BindPresenter<SurvivorBannerPopupView, SurvivorBannerPopupPresenter>();
            Core.UI.BindPresenter<SurvivorPauseTalentPopupView, SurvivorPauseTalentPopupPresenter>();
            Core.UI.BindPresenter<SurvivorGameOverPopupView, SurvivorGameOverPopupPresenter>();

            state.MetaSave = await Core.Storage.LoadAsync(
                "survivor_meta",
                new SurvivorMetaSaveData(),
                StorageOptions.Secure("Survivor_Meta", compress: true),
                ct);
            state.ApplyMetaTalents();

            // Uncap FPS for 10x Horde performance stress benchmarking (VSync OFF, TargetFrameRate = -1)
            if (Core.TryGet<IPerformanceService>(out var perf))
                perf.SetAdaptiveGuardEnabled(false);
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;

            sim.SetupRuntimeScene(ResolveOrBuildRuntimeScene());

            Core.Audio.PlayMusic("bgm_survivor_action", crossFadeSeconds: 0.6f, volume: 0.45f);
            await Core.UI.OpenAsync<SurvivorHudView>(ct: ct);
        }

        private SurvivorSceneSetup ResolveOrBuildRuntimeScene()
        {
            if (_arenaRoot == null)
            {
                var arenaGo = new GameObject("Runtime_SurvivorArena");
                _runtimeCreatedObjects.Add(arenaGo);
                _arenaRoot = arenaGo.transform;

                var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                ground.name = "Ground";
                ground.transform.SetParent(_arenaRoot, false);
                ground.transform.localScale = new Vector3(12f, 1f, 12f);
                ground.GetComponent<Renderer>().material.color = new Color(0.12f, 0.16f, 0.14f);
            }

            if (FindFirstObjectByType<Light>() == null)
            {
                var lGo = new GameObject("SunLight");
                var l = lGo.AddComponent<Light>();
                l.type = LightType.Directional;
                l.intensity = 1.15f;
                lGo.transform.rotation = Quaternion.Euler(55f, -35f, 0f);
                _runtimeCreatedObjects.Add(lGo);
            }

            if (_playerRig == null)
            {
                var playerGo = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                playerGo.name = "Survivor_Player";
                playerGo.transform.position = new Vector3(0f, 0.8f, 0f);
                playerGo.GetComponent<Renderer>().material.color = new Color(0.18f, 0.72f, 1f);
                _runtimeCreatedObjects.Add(playerGo);
                _playerRig = playerGo.transform;
            }

            if (_topDownCamera == null)
                _topDownCamera = Camera.main;

            if (_topDownCamera == null)
            {
                var camGo = new GameObject("TopDownCamera");
                _topDownCamera = camGo.AddComponent<Camera>();
                _topDownCamera.fieldOfView = 42f;
                camGo.AddComponent<AudioListener>();
                camGo.tag = "MainCamera";
                _runtimeCreatedObjects.Add(camGo);
            }
            _topDownCamera.transform.position = _playerRig.position + new Vector3(0f, 20f, -11.5f);
            _topDownCamera.transform.LookAt(_playerRig.position);

            var enemyPrefab = _enemyPrefab != null ? _enemyPrefab : CreateFallbackEnemyPrefab();
            var bulletPrefab = _bulletPrefab != null ? _bulletPrefab : CreateFallbackBulletPrefab();
            var gemPrefab = _xpGemPrefab != null ? _xpGemPrefab : CreateFallbackGemPrefab();
            var vfxPrefab = _hitBurstVfxPrefab != null ? _hitBurstVfxPrefab : CreateFallbackHitVfxPrefab();

            return new SurvivorSceneSetup
            {
                Player = _playerRig,
                TopDownCamera = _topDownCamera,
                EnemyPrefab = enemyPrefab,
                BulletPrefab = bulletPrefab,
                EnemyOrbPrefab = _enemyOrbPrefab,
                SawbladePrefab = _sawbladePrefab,
                LightningBeamPrefab = _lightningBeamPrefab,
                FireballPrefab = _fireballPrefab,
                BossTelegraphPrefab = _bossTelegraphPrefab,
                GemPrefab = gemPrefab,
                PickupPrefab = _pickupOrbPrefab,
                HitBurstVfxPrefab = vfxPrefab
            };
        }

        private SurvivorEnemyVisual CreateFallbackEnemyPrefab()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "Template_Enemy";
            Destroy(go.GetComponent<Collider>());
            go.SetActive(false);
            _runtimeCreatedObjects.Add(go);
            return go.AddComponent<SurvivorEnemyVisual>();
        }

        private SurvivorBulletVisual CreateFallbackBulletPrefab()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = "Template_Bullet";
            go.transform.localScale = new Vector3(0.26f, 0.26f, 0.72f);
            Destroy(go.GetComponent<Collider>());
            go.GetComponent<Renderer>().material.color = new Color(1f, 0.90f, 0.26f);
            go.SetActive(false);
            _runtimeCreatedObjects.Add(go);
            return go.AddComponent<SurvivorBulletVisual>();
        }

        private SurvivorXpGemVisual CreateFallbackGemPrefab()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "Template_XpGem";
            go.transform.localScale = Vector3.one * 0.42f;
            Destroy(go.GetComponent<Collider>());
            go.GetComponent<Renderer>().material.color = new Color(0.22f, 0.96f, 0.42f);
            go.SetActive(false);
            _runtimeCreatedObjects.Add(go);
            return go.AddComponent<SurvivorXpGemVisual>();
        }

        private GameObject CreateFallbackHitVfxPrefab()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = "Template_HitVfx";
            go.transform.localScale = Vector3.one * 0.55f;
            Destroy(go.GetComponent<Collider>());
            go.GetComponent<Renderer>().material.color = new Color(1f, 0.65f, 0.15f);
            go.SetActive(false);
            _runtimeCreatedObjects.Add(go);
            return go;
        }

        private IUIViewCatalog CreateFallbackUiCatalog()
        {
            var hud = CreateViewTemplate<SurvivorHudView>("SurvivorHud_Template");
            hud.BuildProceduralLayout();

            var upgrade = CreateViewTemplate<SurvivorUpgradePopupView>("SurvivorUpgradePopup_Template");
            upgrade.BuildProceduralLayout();

            var banner = CreateViewTemplate<SurvivorBannerPopupView>("SurvivorBannerPopup_Template");
            banner.BuildProceduralLayout();

            var pause = CreateViewTemplate<SurvivorPauseTalentPopupView>("SurvivorPauseShop_Template");
            pause.BuildProceduralLayout();

            var gameOver = CreateViewTemplate<SurvivorGameOverPopupView>("SurvivorGameOver_Template");
            gameOver.BuildProceduralLayout();

            return new DictionaryUIViewCatalog()
                .MapPrefab(hud)
                .MapPrefab(upgrade)
                .MapPrefab(banner)
                .MapPrefab(pause)
                .MapPrefab(gameOver);
        }

        private TView CreateViewTemplate<TView>(string name) where TView : UIViewBase
        {
            var go = new GameObject(name);
            var view = go.AddComponent<TView>();
            go.SetActive(false);
            _runtimeCreatedObjects.Add(go);
            return view;
        }

        private static void EnsureEventSystem()
        {
            if (FindFirstObjectByType<EventSystem>() != null) return;
            var es = new GameObject("EventSystem");
            es.AddComponent<EventSystem>();
            es.AddComponent<StandaloneInputModule>();
        }

        private static AudioLibrarySO CreateProceduralAudioLibrary()
        {
            var lib = ScriptableObject.CreateInstance<AudioLibrarySO>();
            AddTone(lib, "sfx_surv_kunai", 680f, 340f, 0.06f, AudioChannel.Sfx, 0.26f, 0.05f, 4, 0.10f);
            AddTone(lib, "sfx_surv_lightning", 1100f, 220f, 0.14f, AudioChannel.Sfx, 0.36f, 0.10f, 3, 0.08f);
            AddTone(lib, "sfx_surv_fireball", 240f, 70f, 0.20f, AudioChannel.Sfx, 0.42f, 0.10f, 3, 0.08f);
            AddTone(lib, "sfx_surv_gem", 520f, 820f, 0.06f, AudioChannel.Sfx, 0.26f, 0.04f, 5, 0.12f);
            AddTone(lib, "sfx_surv_levelup", 440f, 880f, 0.28f, AudioChannel.Ui, 0.50f, 0.12f, 2, 0.0f);
            AddTone(lib, "sfx_surv_boss", 180f, 95f, 0.35f, AudioChannel.Ui, 0.55f, 0.30f, 2, 0.0f);
            AddTone(lib, "sfx_ui_click", 760f, 960f, 0.04f, AudioChannel.Ui, 0.35f, 0.03f, 3, 0.04f);
            AddTone(lib, "bgm_survivor_action", 110f, 165f, 1.2f, AudioChannel.Music, 0.25f, 0.0f, 1, 0.0f, loop: true);

            // Legacy key compatibility
            AddTone(lib, "surv_shoot", 640f, 320f, 0.06f, AudioChannel.Sfx, 0.25f, 0.06f, 4, 0.1f);
            AddTone(lib, "surv_pop", 280f, 520f, 0.07f, AudioChannel.Sfx, 0.30f, 0.05f, 4, 0.15f);
            AddTone(lib, "surv_levelup", 440f, 880f, 0.25f, AudioChannel.Ui, 0.50f, 0.10f, 2, 0.0f);
            return lib;
        }

        private static void AddTone(AudioLibrarySO lib, string id, float f0, float f1, float dur, AudioChannel channel, float vol, float cd, int poly, float pitchVar, bool loop = false)
        {
            lib.Entries.Add(new AudioClipEntry
            {
                Id = id,
                DirectClip = MakeToneClip(id, f0, f1, dur),
                Channel = channel,
                DefaultVolume = vol,
                CooldownSeconds = cd,
                MaxPolyphony = poly,
                PitchVariance = pitchVar,
                Loop = loop
            });
        }

        private static AudioClip MakeToneClip(string name, float startFreq, float endFreq, float duration)
        {
            int sr = 22050;
            int count = Mathf.CeilToInt(sr * duration);
            var data = new float[count];
            float phase = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float freq = Mathf.Lerp(startFreq, endFreq, t);
                phase += 2f * Mathf.PI * freq / sr;
                data[i] = Mathf.Sin(phase) * (1f - t) * 0.35f;
            }
            var clip = AudioClip.Create(name, count, 1, sr, false);
            clip.SetData(data, 0);
            return clip;
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            for (int i = 0; i < _runtimeCreatedObjects.Count; i++)
            {
                if (_runtimeCreatedObjects[i] != null)
                    Destroy(_runtimeCreatedObjects[i]);
            }
            _runtimeCreatedObjects.Clear();

            if (_runtimeAudioLib != null)
            {
                Destroy(_runtimeAudioLib);
                _runtimeAudioLib = null;
            }
        }
    }
}
