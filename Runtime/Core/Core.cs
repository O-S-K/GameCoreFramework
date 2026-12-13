using System;
using System.Collections.Generic;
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
        public static IUIService UI => Cached<IUIService>();
        public static IAudioService Audio => Cached<IAudioService>();
        public static IPrefabPoolService Pool => Cached<IPrefabPoolService>();
        public static IStorageService Storage => Cached<IStorageService>();
        public static IAutoSaveService AutoSave => Cached<IAutoSaveService>();
        public static ISceneLoader Scene => Cached<ISceneLoader>();
        public static IAssetProvider Assets => Cached<IAssetProvider>();
        public static IWebService Web => Cached<IWebService>();
        public static IEventBus Events => Cached<IEventBus>();
        public static ITimeService Time => Cached<ITimeService>();
        public static ITickService Tick => Cached<ITickService>();
        public static IPerformanceService Performance => Cached<IPerformanceService>();
        public static IDataTableService Data => Cached<IDataTableService>();
        public static ILogService Log => Cached<ILogService>();

        /// <summary>Resolve any custom project service registered in the container.</summary>
        public static T Get<T>() where T : class => Cached<T>();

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
        public static void OverrideForTest(ServiceContainer testContainer)
        {
            _testOverride = testContainer;
            ClearCache();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            _testOverride = null;
            ClearCache();
        }

        // ------------------------------------------------------------------------------------------------
        // Per-type singleton cache: Core.UI / Core.Get<T>() cost one reference + one int compare after the first call
        // instead of a dictionary lookup, so they are safe to use in hot paths. The cache is keyed on the active
        // container instance and its Version, so re-registration, disposal, a new root, or a test override all invalidate it.
        // Transient and child-scope services are never cached.
        // ------------------------------------------------------------------------------------------------
        private static readonly List<Action> k_CacheClearers = new List<Action>(16);

        private static class Slot<T> where T : class
        {
            public static T Value;
            public static ServiceContainer Owner;
            public static int Version;
            public static bool ClearerRegistered;

            public static void Clear()
            {
                Value = null;
                Owner = null;
            }
        }

        private static T Cached<T>() where T : class
        {
            var container = _testOverride ?? GameCoreContext.RootContainer;
            if (container == null)
                throw new InvalidOperationException(
                    "[GameCore] Core is not initialized yet. Add a GameCoreRoot / AppBootstrapper to your scene (Menu: GameCore -> Quick Setup Scene).");

            if (ReferenceEquals(Slot<T>.Owner, container) && Slot<T>.Version == container.Version)
                return Slot<T>.Value;

            if (!container.TryResolveCacheable<T>(out var service, out bool cacheable))
                throw new InvalidOperationException(
                    $"[ServiceContainer] Service '{typeof(T).FullName}' is not registered in this scope or any parent scope.");

            if (cacheable)
            {
                // Read Version after resolving: creating the singleton may itself register more services.
                Slot<T>.Value = service;
                Slot<T>.Owner = container;
                Slot<T>.Version = container.Version;
                if (!Slot<T>.ClearerRegistered)
                {
                    Slot<T>.ClearerRegistered = true;
                    k_CacheClearers.Add(Slot<T>.Clear);
                }
            }

            return service;
        }

        internal static void ClearCache()
        {
            for (int i = 0; i < k_CacheClearers.Count; i++)
                k_CacheClearers[i]();
        }
    }
}
