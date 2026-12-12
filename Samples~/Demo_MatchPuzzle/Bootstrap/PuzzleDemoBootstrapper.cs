using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Assets;
using GameCore.Audio;
using GameCore.Data;
using GameCore.Kernel;
using GameCore.Performance;
using GameCore.Pooling;
using GameCore.Scene;
#if GAMECORE_SECURITY
using GameCore.Security;
#endif
using GameCore.Storage;
using GameCore.UI;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.EventSystems;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace GameCore.Demo.MatchPuzzle
{
    /// <summary>
    /// Composition Root for Demo 3: Match-3 Saga Puzzle.
    /// Works BOTH when wired with real Editor-built Prefabs/Catalogs/Sprites/Scene
    /// AND when instantiated dynamically in headless PlayMode tests (procedural fallback).
    /// </summary>
    public sealed class PuzzleDemoBootstrapper : AppBootstrapper
    {
        [Header("Real Editor-Built Catalogs (Optional — auto-falls back if null)")]
        [SerializeField] private AudioLibrarySO _audioLibrary;
        [SerializeField] private UICatalogSO _uiCatalog;
        [SerializeField] private PoolCatalogSO _poolCatalog;

        [Header("Real Art & Pooled VFX Prefabs")]
        [SerializeField] private Sprite[] _gemSprites = new Sprite[6];
        [SerializeField] private Sprite _iceSprite;
        [SerializeField] private Sprite _panelSprite;
        [SerializeField] private GameObject _gemBurstVfxPrefab;
        [SerializeField] private GameObject _floatingBannerPrefab;

        private readonly List<GameObject> _runtimeTemplates = new();
        private AudioLibrarySO _runtimeAudioLib;
        private GameObject _resolvedBurstVfxPrefab;
        private GameObject _resolvedFloatingBannerPrefab;
#if GAMECORE_SECURITY
        private Action<SecurityViolationInfo> _securityHandler;
#else
        // GameCore.Security (com.gamecore.security) is optional: without it the demo uses a fixed local save key and skips integrity checks.
        private const string FallbackSaveKey = "GameCore.Demo.MatchPuzzle.LocalSaveKey";
#endif

        public static BootReport LastBootReport { get; private set; }

        protected override void ConfigureRoot(ServiceContainer container)
        {
            IUIViewCatalog uiCatalog = _uiCatalog;
            if (uiCatalog == null)
            {
                var boardPrefab = CreateBoardViewPrefab();
                var levelItemPrefab = CreateLevelItemPrefab();
                var levelSelectPrefab = CreateLevelSelectPrefab(levelItemPrefab);
                var resultPrefab = CreateResultPopupPrefab();
                var settingsPrefab = CreateSettingsPopupPrefab();
                var milestonePrefab = CreateMilestonePopupPrefab();

                uiCatalog = new DictionaryUIViewCatalog()
                    .MapPrefab(boardPrefab)
                    .MapPrefab(levelSelectPrefab)
                    .MapPrefab(resultPrefab)
                    .MapPrefab(settingsPrefab)
                    .MapPrefab(milestonePrefab);
            }

            _resolvedBurstVfxPrefab = _gemBurstVfxPrefab != null ? _gemBurstVfxPrefab : CreateProceduralBurstVfxPrefab();
            _resolvedFloatingBannerPrefab = _floatingBannerPrefab != null ? _floatingBannerPrefab : CreateProceduralBannerPrefab();

            AudioLibrarySO audioLib = _audioLibrary;
            if (audioLib == null)
            {
                _runtimeAudioLib = CreateProceduralAudioLibrary();
                audioLib = _runtimeAudioLib;
            }

            // Register V1 -> V2 Save Migrator BEFORE StorageService resolves ResolveAll<ISaveMigrator>()
            container.RegisterCollectionItem<ISaveMigrator>(_ => new PuzzleSaveV1ToV2Migrator());

            // Fallback core installers only when GameCoreRoot isn't attached in the Scene
            if (GetComponentInChildren<GameCoreRoot>() == null)
            {
                container
                    .Install(new AssetsModuleInstaller(useAddressables: false))
                    .Install(new PoolingModuleInstaller(_poolCatalog))
#if GAMECORE_SECURITY
                    .Install(new StorageModuleInstaller(encryptionPassphrase: GameCoreSecurityConfigSO.ResolveActiveBundleKey()))
#else
                    .Install(new StorageModuleInstaller(encryptionPassphrase: FallbackSaveKey))
#endif
                    .Install(new SceneModuleInstaller(useAddressables: false))
                    .Install(new UIModuleInstaller(uiCatalog, UIRootConfig.PortraitOverlay, GameCoreRoot.ResolveTransition(new CanvasGroupFadeTransition(0.12f))))
                    .Install(new AudioModuleInstaller(audioLib))
                    .Install(new PerformanceModuleInstaller())
                    .Install(new DataModuleInstaller());
            }

            // 1-line auto-wired registration!
            container.RegisterInstance(new PuzzleVfxPrefabs(_resolvedBurstVfxPrefab, _resolvedFloatingBannerPrefab));
            container.RegisterSingleton<IConfigRepository<int, PuzzleLevelConfig>>(c =>
            {
                c.TryResolve<IDataTableService>(out var dataSvc);
                return new PuzzleLevelRepository(dataSvc);
            });
            container.Register<PuzzleBoardEngine>();
            container.Register<PuzzleSessionState>();
            container.Register<IStateMachine, AsyncStateMachine>();
            container.Register<PuzzleGameController>();
            container.Register<PuzzleBackKeyHandler>();
        }

        protected override async UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)
        {
            EnsureEventSystem();

            var fsm = Core.Get<IStateMachine>();
            var state = Core.Get<PuzzleSessionState>();
            var controller = Core.Get<PuzzleGameController>();

            // Ensure Back key handler is resolved & ticked
            Core.Get<PuzzleBackKeyHandler>();

            // Register scene-bound VFX pools (if PoolCatalogSO wasn't provided, prewarm procedural pools)
            Core.Pool.RegisterSceneBoundGroup("PuzzleVFX");
            Core.Pool.RegisterSceneBoundGroup("PuzzleUI_FX");
            if (_poolCatalog == null)
            {
                Core.Pool.Prewarm(_resolvedBurstVfxPrefab, 8, "PuzzleVFX", 48, PoolLimitMode.RecycleOldest);
                Core.Pool.Prewarm(_resolvedFloatingBannerPrefab, 6, "PuzzleUI_FX", 20, PoolLimitMode.RecycleOldest);
            }

            // 1-line auto-wired FSM states & MVP presenters
            fsm.AddState(Core.Create<PuzzleInputState>());
            fsm.AddState(Core.Create<PuzzleResolveState>());
            fsm.AddState(Core.Create<PuzzleBoosterHammerState>());
            fsm.AddState(Core.Create<PuzzleDeadlockShuffleState>());
            fsm.AddState(Core.Create<PuzzleEndState>());

            Core.UI.BindPresenter<PuzzleBoardView, PuzzleBoardPresenter>();
            Core.UI.BindPresenter<PuzzleLevelSelectPopupView, PuzzleLevelSelectPresenter>();
            Core.UI.BindPresenter<PuzzleResultPopupView, PuzzleResultPopupPresenter>();
            Core.UI.BindPresenter<PuzzleSettingsPopupView, PuzzleSettingsPopupPresenter>();
            Core.UI.BindPresenter<PuzzleMilestonePopupView, PuzzleMilestonePopupPresenter>();

            // Structured Cold-Start Boot Pipeline (Critical Save/Art + Optional Timeout-Protected External Hooks)
            var bootPipeline = new AsyncBootPipeline(Core.Events, Core.Log);
            bootPipeline
                .AddStep("LoadEncryptedSave", async (_, token) =>
                {
                    state.SaveData = await Core.Storage.LoadAsync(
                        PuzzleGameController.ProgressSaveKey,
                        new PuzzleProgressSaveData(),
                        StorageOptions.Secure(PuzzleGameController.ProgressSubFolder, compress: true),
                        token);
                    state.SyncInventoryFromSave();
                }, weight: 2f, maxRetries: 1, timeoutSeconds: 5f, isOptional: false)
                .AddParallel("ParallelStartupChecks",
#if GAMECORE_SECURITY
                    new DelegateBootStep("SecurityIntegrity", (_, token) =>
                    {
                        _securityHandler = info =>
                        {
                            state.SecurityTamperDetected = true;
                            Core.Log.Warn($"Security violation detected in MatchPuzzle: {info.Type} - {info.Detail}", "Security");
                        };
                        SecurityEvents.OnViolationDetected += _securityHandler;
                        AppIntegrityGuard.VerifyPackageOnBoot(ct: token);
                        return UniTask.CompletedTask;
                    }, weight: 1f, timeoutSeconds: 2f, isOptional: true),
#endif
                    new DelegateBootStep("ExternalSdkHookSlot", (_, __) =>
                    {
                        // Plug your own Studio SDK init here with timeoutSeconds + isOptional: true
                        // so slow/offline networks never hang the Splash screen.
                        return UniTask.CompletedTask;
                    }, weight: 1f, timeoutSeconds: 3f, isOptional: true),
                    new DelegateBootStep("LoadArtSprites", async (_, token) =>
                    {
                        await EnsureArtSpritesLoadedAsync(token);
                    }, weight: 2f, timeoutSeconds: 10f, isOptional: false));

            LastBootReport = await bootPipeline.RunWithReportAsync(ct: ct);
            Core.Log.Info(LastBootReport.ToSummaryString(), "Boot");

            if (Core.TryGet<IPerformanceService>(out var perf))
            {
                Core.Log.Info(
                    $"Performance initialized: ActiveTier={perf.ActiveTier} (Detected={perf.DetectedTier}) | TargetFPS={perf.TargetFrameRate} | RenderScale={perf.RenderScale:0.00}x",
                    "Performance");
            }

            // Start chill BGM crossfade
            // Unlock FPS for high-refresh Combo FX & Auto-Play stress benchmarking
            if (Core.TryGet<IPerformanceService>(out var perfSvc))
                perfSvc.SetAdaptiveGuardEnabled(false);
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;

            Core.Audio.PlayMusic("bgm_puzzle_chill", crossFadeSeconds: 0.6f, volume: 0.45f);

            // Open main board view & start highest unlocked Saga level
            var boardView = await Core.UI.OpenAsync<PuzzleBoardView>(ct: ct);
            if (boardView != null && _gemSprites != null && _gemSprites.Length > 0 && _gemSprites[0] != null)
                boardView.ApplyArtAssets(_gemSprites, _iceSprite, _panelSprite);

            await controller.StartLevelAsync(state.SaveData.HighestUnlockedLevel, ct);
        }

        private async UniTask EnsureArtSpritesLoadedAsync(CancellationToken ct)
        {
            if (_gemSprites != null && _gemSprites.Length >= 6 && _gemSprites[0] != null)
                return;

            _gemSprites = new Sprite[6];
            for (int i = 0; i < 6; i++)
                _gemSprites[i] = await LoadSpriteAddressableSafeAsync($"spr_gem_{i}", ct);

            if (_iceSprite == null)
                _iceSprite = await LoadSpriteAddressableSafeAsync("spr_ice_blocker", ct);
            if (_panelSprite == null)
                _panelSprite = await LoadSpriteAddressableSafeAsync("spr_ui_panel_rounded", ct);
        }

        private static async UniTask<Sprite> LoadSpriteAddressableSafeAsync(string key, CancellationToken ct)
        {
            try
            {
                var op = Addressables.LoadAssetAsync<Sprite>(key);
                while (!op.IsDone)
                {
                    ct.ThrowIfCancellationRequested();
                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
                }
                return op.Status == AsyncOperationStatus.Succeeded ? op.Result : null;
            }
            catch (Exception ex)
            {
                Core.Log.Warn($"Addressables sprite '{key}' load skipped: {ex.Message}", "Assets");
                return null;
            }
        }

        protected override void OnDestroy()
        {
#if GAMECORE_SECURITY
            if (_securityHandler != null)
            {
                SecurityEvents.OnViolationDetected -= _securityHandler;
                _securityHandler = null;
            }
#endif
            base.OnDestroy();
            for (int i = 0; i < _runtimeTemplates.Count; i++)
            {
                if (_runtimeTemplates[i] != null)
                    Destroy(_runtimeTemplates[i]);
            }
            _runtimeTemplates.Clear();

            if (_runtimeAudioLib != null)
            {
                Destroy(_runtimeAudioLib);
                _runtimeAudioLib = null;
            }
        }

        private static void EnsureEventSystem()
        {
            if (FindFirstObjectByType<EventSystem>() != null) return;
            var es = new GameObject("EventSystem");
            es.AddComponent<EventSystem>();
            es.AddComponent<StandaloneInputModule>();
        }

        private PuzzleBoardView CreateBoardViewPrefab()
        {
            var go = new GameObject("PuzzleBoardView_Template");
            var view = go.AddComponent<PuzzleBoardView>();
            view.BuildProceduralLayout(_gemSprites, _iceSprite, _panelSprite);
            go.SetActive(false);
            _runtimeTemplates.Add(go);
            return view;
        }

        private LevelGridItemView CreateLevelItemPrefab()
        {
            var go = new GameObject("LevelGridItem_Template");
            var item = go.AddComponent<LevelGridItemView>();
            item.BuildProceduralItem(_panelSprite);
            go.SetActive(false);
            _runtimeTemplates.Add(go);
            return item;
        }

        private PuzzleLevelSelectPopupView CreateLevelSelectPrefab(LevelGridItemView itemPrefab)
        {
            var go = new GameObject("PuzzleLevelSelect_Template");
            var view = go.AddComponent<PuzzleLevelSelectPopupView>();
            view.BuildProceduralLayout(itemPrefab, _panelSprite);
            go.SetActive(false);
            _runtimeTemplates.Add(go);
            return view;
        }

        private PuzzleResultPopupView CreateResultPopupPrefab()
        {
            var go = new GameObject("PuzzleResultPopup_Template");
            var view = go.AddComponent<PuzzleResultPopupView>();
            view.BuildProceduralLayout(_panelSprite);
            go.SetActive(false);
            _runtimeTemplates.Add(go);
            return view;
        }

        private PuzzleSettingsPopupView CreateSettingsPopupPrefab()
        {
            var go = new GameObject("PuzzleSettingsPopup_Template");
            var view = go.AddComponent<PuzzleSettingsPopupView>();
            view.BuildProceduralLayout(_panelSprite);
            go.SetActive(false);
            _runtimeTemplates.Add(go);
            return view;
        }

        private PuzzleMilestonePopupView CreateMilestonePopupPrefab()
        {
            var go = new GameObject("PuzzleMilestonePopup_Template");
            var view = go.AddComponent<PuzzleMilestonePopupView>();
            view.BuildProceduralLayout(_panelSprite);
            go.SetActive(false);
            _runtimeTemplates.Add(go);
            return view;
        }

        private GameObject CreateProceduralBurstVfxPrefab()
        {
            var go = new GameObject("GemBurstVfx_Template");
            go.SetActive(false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.duration = 0.4f;
            main.startLifetime = 0.38f;
            main.startSpeed = 3.5f;
            main.startSize = 0.35f;
            main.maxParticles = 24;
            var emission = ps.emission;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 14) });
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.radius = 0.25f;

            var vfx = go.AddComponent<PuzzleGemBurstVfx>();
            vfx.BindParticleSystem(ps);
            go.SetActive(false);
            _runtimeTemplates.Add(go);
            return go;
        }

        private GameObject CreateProceduralBannerPrefab()
        {
            var go = new GameObject("FloatingBanner_Template");
            var banner = go.AddComponent<PuzzleFloatingBanner>();
            banner.BuildProceduralBanner();
            go.SetActive(false);
            _runtimeTemplates.Add(go);
            return go;
        }

        private static AudioLibrarySO CreateProceduralAudioLibrary()
        {
            var lib = ScriptableObject.CreateInstance<AudioLibrarySO>();
            lib.Entries.Add(MakeEntry("sfx_puz_swap", AudioChannel.Sfx, 320f, 580f, 0.10f, 0.40f, 0.03f, 4, false));
            lib.Entries.Add(MakeEntry("sfx_puz_invalid", AudioChannel.Sfx, 200f, 110f, 0.14f, 0.45f, 0.06f, 2, false));
            lib.Entries.Add(MakeEntry("sfx_puz_match", AudioChannel.Sfx, 520f, 820f, 0.14f, 0.48f, 0.03f, 5, false));
            lib.Entries.Add(MakeEntry("sfx_puz_special", AudioChannel.Sfx, 420f, 1180f, 0.24f, 0.55f, 0.04f, 4, false));
            lib.Entries.Add(MakeEntry("sfx_puz_win", AudioChannel.Ui, 440f, 990f, 0.38f, 0.60f, 0.15f, 1, false));
            lib.Entries.Add(MakeEntry("sfx_ui_click", AudioChannel.Ui, 820f, 960f, 0.05f, 0.35f, 0.02f, 3, false));
            lib.Entries.Add(MakeEntry("bgm_puzzle_chill", AudioChannel.Music, 220f, 261.63f, 1.0f, 0.12f, 0f, 1, true));
            return lib;
        }

        private static AudioClipEntry MakeEntry(
            string id, AudioChannel channel, float f1, float f2, float dur,
            float vol, float cooldown, int maxPoly, bool loop)
        {
            return new AudioClipEntry
            {
                Id = id,
                DirectClip = MakeChime(id, f1, f2, dur),
                Channel = channel,
                DefaultVolume = vol,
                CooldownSeconds = cooldown,
                MaxPolyphony = maxPoly,
                Loop = loop
            };
        }

        private static AudioClip MakeChime(string name, float f1, float f2, float duration)
        {
            int sr = 22050;
            int n = Mathf.CeilToInt(sr * duration);
            var data = new float[n];
            float phase = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / n;
                phase += 2f * Mathf.PI * Mathf.Lerp(f1, f2, t) / sr;
                data[i] = Mathf.Sin(phase) * (1f - t * 0.85f) * 0.42f;
            }
            var clip = AudioClip.Create(name, n, 1, sr, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
