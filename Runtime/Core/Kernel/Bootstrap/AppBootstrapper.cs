using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace GameCore.Kernel
{
    public static class GameCoreContext
    {
        public static ServiceContainer RootContainer { get; internal set; }
        public static IServiceScope Root => RootContainer;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            RootContainer = null;
        }
    }

    /// <summary>
    /// Single MonoBehaviour bridge between Unity Engine callbacks and the pure-C# GameCore kernel.
    /// </summary>
    [DefaultExecutionOrder(-1000)]
    public abstract class AppBootstrapper : MonoBehaviour
    {
        [SerializeField] private bool _dontDestroyOnLoad = true;
        [SerializeField] private bool _validateContainerOnBoot = true;
        [SerializeField] private bool _autoInstallChildInstallers = true;
        [SerializeField] private MonoModuleInstaller[] _explicitInstallers;

        private ServiceContainer _rootContainer;
        private TickRunner _tickRunner;
        private CancellationTokenSource _appCts;

        public IServiceScope RootScope => _rootContainer;
        public TickRunner TickRunner => _tickRunner;
        public CancellationToken AppCancellationToken => _appCts?.Token ?? CancellationToken.None;

        public event Action<bool> OnPauseChanged;
        public event Action<bool> OnFocusChanged;
        public event Action OnQuitting;

        protected virtual void Awake()
        {
            if (GameCoreContext.Root != null)
            {
                Destroy(gameObject);
                return;
            }

            if (_dontDestroyOnLoad)
                DontDestroyOnLoad(gameObject);

            _appCts = new CancellationTokenSource();

            var log = CreateLogService();
            _tickRunner = new TickRunner(log);
            _rootContainer = new ServiceContainer(_tickRunner);

            // Kernel primitives
            _rootContainer.RegisterInstance<ILogService>(log);
            _rootContainer.RegisterInstance(_tickRunner, ownsLifetime: true);
            _rootContainer.RegisterInstance<ITickService>(_tickRunner, ownsLifetime: false);
            _rootContainer.RegisterInstance<ITimeService>(new TimeService(_tickRunner), ownsLifetime: true);
            _rootContainer.RegisterInstance<IEventBus>(new EventBus(log), ownsLifetime: true);
            _rootContainer.RegisterInstance(this);

            // 1. Install visible Scene MonoModuleInstallers first (explicit array, then children)
            InstallSceneModules(_rootContainer);

            // 2. Allow game-specific code registration in subclass
            ConfigureRoot(_rootContainer);
            GameCoreContext.RootContainer = _rootContainer;

            BootRoutineAsync(_appCts.Token).Forget();
        }

        private void InstallSceneModules(ServiceContainer container)
        {
            var installed = new System.Collections.Generic.HashSet<MonoModuleInstaller>();

            if (_explicitInstallers != null)
            {
                for (int i = 0; i < _explicitInstallers.Length; i++)
                {
                    var inst = _explicitInstallers[i];
                    if (inst != null && inst.IsModuleEnabled && installed.Add(inst))
                        container.Install(inst);
                }
            }

            if (_autoInstallChildInstallers)
            {
                var children = GetComponentsInChildren<MonoModuleInstaller>(includeInactive: false);
                for (int i = 0; i < children.Length; i++)
                {
                    var inst = children[i];
                    if (inst != null && inst.IsModuleEnabled && installed.Add(inst))
                        container.Install(inst);
                }
            }
        }

        private async UniTaskVoid BootRoutineAsync(CancellationToken ct)
        {
            try
            {
                if (_validateContainerOnBoot)
                    _rootContainer.Validate();

                await _rootContainer.InitializeAsync(ct);
                await OnBootCompletedAsync(_rootContainer, ct);
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown cancellation
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }

        protected virtual ILogService CreateLogService() => new LogService();

        protected abstract void ConfigureRoot(ServiceContainer container);

        protected virtual UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct) => UniTask.CompletedTask;

        private void Update() => _tickRunner?.Tick(Time.deltaTime, Time.unscaledDeltaTime);
        private void FixedUpdate() => _tickRunner?.FixedTick(Time.fixedDeltaTime);
        private void LateUpdate() => _tickRunner?.LateTick(Time.deltaTime);

        private void OnApplicationPause(bool pauseStatus) => OnPauseChanged?.Invoke(pauseStatus);
        private void OnApplicationFocus(bool hasFocus) => OnFocusChanged?.Invoke(hasFocus);

        private void OnApplicationQuit() => OnQuitting?.Invoke();

        protected virtual void OnDestroy()
        {
            if (GameCoreContext.RootContainer == _rootContainer)
            {
                GameCoreContext.RootContainer = null;
                Core.ClearCache(); // drop cached service references so the old container can be collected
            }

            if (_appCts != null)
            {
                _appCts.Cancel();
                _appCts.Dispose();
                _appCts = null;
            }

            _rootContainer?.Dispose();
            _rootContainer = null;
            _tickRunner = null;
        }
    }
}
