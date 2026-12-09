using System;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore
{
    /// <summary>
    /// Simple, IntelliSense-friendly entry point to every GameCore service.
    /// Thin facade over the active ServiceContainer — still 100% interface-backed, mockable, and extensible via Core.Get&lt;T&gt;().
    /// </summary>
    public static class Core
    {
        private static ServiceContainer _testOverride;

        public static bool IsReady => (_testOverride ?? GameCoreContext.RootContainer) != null;

        public static IServiceScope Scope =>
            _testOverride ?? GameCoreContext.RootContainer
            ?? throw new InvalidOperationException(
                "[GameCore] Core is not initialized yet. Add a GameCoreRoot / AppBootstrapper to your scene (Menu: GameCore -> Quick Setup Scene).");

        // Standard Core Services (Interface-backed, zero tight coupling)
        public static IUIService UI => Scope.Resolve<IUIService>();
        public static IAudioService Audio => Scope.Resolve<IAudioService>();
        public static IPrefabPoolService Pool => Scope.Resolve<IPrefabPoolService>();
        public static IStorageService Storage => Scope.Resolve<IStorageService>();
        public static IAutoSaveService AutoSave => Scope.Resolve<IAutoSaveService>();
        public static ISceneLoader Scene => Scope.Resolve<ISceneLoader>();
        public static IAssetProvider Assets => Scope.Resolve<IAssetProvider>();
        public static IWebService Web => Scope.Resolve<IWebService>();
        public static IEventBus Events => Scope.Resolve<IEventBus>();
        public static ITimeService Time => Scope.Resolve<ITimeService>();
        public static ITickService Tick => Scope.Resolve<ITickService>();
        public static IPerformanceService Performance => Scope.Resolve<IPerformanceService>();
        public static IDataTableService Data => Scope.Resolve<IDataTableService>();
        public static ILogService Log => Scope.Resolve<ILogService>();

        /// <summary>Resolve any custom project service registered in the container.</summary>
        public static T Get<T>() where T : class => Scope.Resolve<T>();

        /// <summary>Instantiate any non-registered class (e.g. FSM State or Presenter) with automatic constructor injection.</summary>
        public static T Create<T>() where T : class => Scope.Create<T>();

        /// <summary>Safely try resolving a service without throwing if it is not registered or Core is not booted.</summary>
        public static bool TryGet<T>(out T service) where T : class
        {
            var container = _testOverride ?? GameCoreContext.RootContainer;
            if (container == null)
            {
                service = null;
                return false;
            }
            return container.TryResolve(out service);
        }

        /// <summary>Allows EditMode/PlayMode Unit Tests to inject a mock ServiceContainer into Core.* calls.</summary>
        public static void OverrideForTest(ServiceContainer testContainer) => _testOverride = testContainer;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState() => _testOverride = null;
    }
}
