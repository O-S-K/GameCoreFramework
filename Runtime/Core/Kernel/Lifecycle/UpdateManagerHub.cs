using System;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace GameCore.Kernel
{
    /// <summary>
    /// Global entry point for Managed Update &amp; Job Update registration.
    /// - Automatically uses Core.Tick (AppBootstrapper's TickRunner) when GameCore is booted.
    /// - Seamlessly falls back to a PlayerLoop-injected standalone TickRunner in scenes without AppBootstrapper.
    /// - Zero GameObject overhead in standalone mode; clean Domain Reload &amp; PlayMode shutdown cleanup.
    /// </summary>
    public static class UpdateManagerHub
    {
        private struct GameCoreStandaloneUpdateLoop { }
        private struct GameCoreStandaloneFixedLoop { }
        private struct GameCoreStandaloneLateLoop { }

        private static TickRunner _standaloneRunner;
        private static bool _playerLoopInstalled;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            UninstallStandalonePlayerLoop();
            _standaloneRunner?.Dispose();
            _standaloneRunner = null;
        }

        /// <summary>
        /// Returns the active ITickService (Core.Tick if initialized, otherwise the PlayerLoop-backed standalone runner).
        /// </summary>
        public static ITickService Active
        {
            get
            {
                if (Core.TryGet<ITickService>(out var service))
                    return service;

                EnsureStandaloneRunner();
                return _standaloneRunner;
            }
        }

        public static void Register(object candidate)
        {
            if (candidate == null) return;
            Active.Register(candidate);
        }

        public static void Unregister(object candidate)
        {
            if (candidate == null) return;
            if (Core.TryGet<ITickService>(out var service))
                service.Unregister(candidate);
            _standaloneRunner?.Unregister(candidate);
        }

        private static void EnsureStandaloneRunner()
        {
            if (_standaloneRunner == null)
                _standaloneRunner = new TickRunner();

            if (!_playerLoopInstalled && Application.isPlaying)
            {
                InstallStandalonePlayerLoop();
                Application.quitting -= OnApplicationQuitting;
                Application.quitting += OnApplicationQuitting;
            }
        }

        private static void OnApplicationQuitting()
        {
            UninstallStandalonePlayerLoop();
            _standaloneRunner?.Dispose();
            _standaloneRunner = null;
        }

        private static void OnStandaloneUpdate()
        {
            if (_standaloneRunner == null || !Application.isPlaying) return;
            _standaloneRunner.Tick(Time.deltaTime, Time.unscaledDeltaTime);
        }

        private static void OnStandaloneFixedUpdate()
        {
            if (_standaloneRunner == null || !Application.isPlaying) return;
            _standaloneRunner.FixedTick(Time.fixedDeltaTime);
        }

        private static void OnStandaloneLateUpdate()
        {
            if (_standaloneRunner == null || !Application.isPlaying) return;
            _standaloneRunner.LateTick(Time.deltaTime);
        }

        private static void InstallStandalonePlayerLoop()
        {
            if (_playerLoopInstalled) return;
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            AddToSubSystem(ref loop, typeof(Update), new PlayerLoopSystem { type = typeof(GameCoreStandaloneUpdateLoop), updateDelegate = OnStandaloneUpdate });
            AddToSubSystem(ref loop, typeof(FixedUpdate), new PlayerLoopSystem { type = typeof(GameCoreStandaloneFixedLoop), updateDelegate = OnStandaloneFixedUpdate });
            AddToSubSystem(ref loop, typeof(PreLateUpdate), new PlayerLoopSystem { type = typeof(GameCoreStandaloneLateLoop), updateDelegate = OnStandaloneLateUpdate });
            PlayerLoop.SetPlayerLoop(loop);
            _playerLoopInstalled = true;
        }

        private static void UninstallStandalonePlayerLoop()
        {
            if (!_playerLoopInstalled) return;
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            RemoveFromSubSystem(ref loop, typeof(Update), typeof(GameCoreStandaloneUpdateLoop));
            RemoveFromSubSystem(ref loop, typeof(FixedUpdate), typeof(GameCoreStandaloneFixedLoop));
            RemoveFromSubSystem(ref loop, typeof(PreLateUpdate), typeof(GameCoreStandaloneLateLoop));
            PlayerLoop.SetPlayerLoop(loop);
            _playerLoopInstalled = false;
        }

        private static void AddToSubSystem(ref PlayerLoopSystem root, Type parentType, PlayerLoopSystem systemToAdd)
        {
            if (root.subSystemList == null) return;
            for (int i = 0; i < root.subSystemList.Length; i++)
            {
                if (root.subSystemList[i].type == parentType)
                {
                    var subs = root.subSystemList[i].subSystemList;
                    int len = subs != null ? subs.Length : 0;
                    var next = new PlayerLoopSystem[len + 1];
                    if (len > 0) Array.Copy(subs, next, len);
                    next[len] = systemToAdd;
                    root.subSystemList[i].subSystemList = next;
                    return;
                }
            }
        }

        private static void RemoveFromSubSystem(ref PlayerLoopSystem root, Type parentType, Type typeToRemove)
        {
            if (root.subSystemList == null) return;
            for (int i = 0; i < root.subSystemList.Length; i++)
            {
                if (root.subSystemList[i].type == parentType)
                {
                    var subs = root.subSystemList[i].subSystemList;
                    if (subs == null || subs.Length == 0) return;

                    int keep = 0;
                    for (int j = 0; j < subs.Length; j++)
                        if (subs[j].type != typeToRemove) keep++;

                    if (keep == subs.Length) return;

                    var next = new PlayerLoopSystem[keep];
                    int k = 0;
                    for (int j = 0; j < subs.Length; j++)
                        if (subs[j].type != typeToRemove) next[k++] = subs[j];

                    root.subSystemList[i].subSystemList = next;
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Ergonomic registration extensions inspired by gilzoide/unity-update-manager.
    /// Works for both MonoBehaviours and pure C# classes implementing ITickable / IUnscaledTickable / IFixedTickable / ILateTickable.
    /// </summary>
    public static class TickRegistrationExtensions
    {
        public static void RegisterInUpdateManager(this ITickable obj) => UpdateManagerHub.Register(obj);
        public static void UnregisterInUpdateManager(this ITickable obj) => UpdateManagerHub.Unregister(obj);

        public static void RegisterInUpdateManager(this IUnscaledTickable obj) => UpdateManagerHub.Register(obj);
        public static void UnregisterInUpdateManager(this IUnscaledTickable obj) => UpdateManagerHub.Unregister(obj);

        public static void RegisterInUpdateManager(this IFixedTickable obj) => UpdateManagerHub.Register(obj);
        public static void UnregisterInUpdateManager(this IFixedTickable obj) => UpdateManagerHub.Unregister(obj);

        public static void RegisterInUpdateManager(this ILateTickable obj) => UpdateManagerHub.Register(obj);
        public static void UnregisterInUpdateManager(this ILateTickable obj) => UpdateManagerHub.Unregister(obj);
    }
}
