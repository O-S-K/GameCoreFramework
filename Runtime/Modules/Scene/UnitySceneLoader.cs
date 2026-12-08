using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;

namespace GameCore.Scene
{
    /// <summary>
    /// Pure UniTask BuildSettings Scene Director supporting:
    /// - Re-entrant IsLoading lock (prevents duplicate scene loads on rapid clicks)
    /// - Full Director transition lifecycle (ISceneTransition: BeforeLoad -> Unload -> Progress -> Activate -> AfterLoad)
    /// - True MinDurationSeconds deferral (keeps allowSceneActivation = false until minDuration elapses)
    /// - Multi-scene (1 Single + N Additive), ReloadCurrentAsync, SetActiveScene, and EventBus lifecycle notifications
    /// </summary>
    public sealed class UnitySceneLoader : ISceneLoader
    {
        private readonly IEventBus _eventBus;
        private readonly ILogService _log;
        private ISceneTransition _defaultTransition;

        public bool IsLoading { get; private set; }
        public string CurrentSceneName => SceneManager.GetActiveScene().name;

        public UnitySceneLoader(IEventBus eventBus = null, ILogService log = null, ISceneTransition defaultTransition = null)
        {
            _eventBus = eventBus;
            _log = log;
            _defaultTransition = defaultTransition;
        }

        public void SetDefaultTransition(ISceneTransition transition) => _defaultTransition = transition;

        public void SetActiveScene(string sceneName)
        {
            if (string.IsNullOrEmpty(sceneName)) return;
            var scene = SceneManager.GetSceneByName(sceneName);
            if (scene.IsValid() && scene.isLoaded)
                SceneManager.SetActiveScene(scene);
            else
                _log?.Warn($"Cannot set active scene '{sceneName}' because it is not loaded.", "Scene");
        }

        public UniTask LoadSingleAsync(string sceneKey, float minDuration = 0f, IProgress<float> progress = null, CancellationToken ct = default)
        {
            var req = new SceneLoadRequest()
                .Add(sceneKey, SceneLoadMode.Single)
                .WithMinDuration(minDuration);
            return LoadAsync(req, progress, ct);
        }

        public UniTask LoadAdditiveAsync(string sceneKey, IProgress<float> progress = null, CancellationToken ct = default)
        {
            var req = new SceneLoadRequest()
                .Add(sceneKey, SceneLoadMode.Additive)
                .WithoutTransition();
            return LoadAsync(req, progress, ct);
        }

        public UniTask ReloadCurrentAsync(float minDuration = 0f, IProgress<float> progress = null, CancellationToken ct = default)
        {
            string current = CurrentSceneName;
            if (string.IsNullOrEmpty(current)) return UniTask.CompletedTask;
            return LoadSingleAsync(current, minDuration, progress, ct);
        }

        public async UniTask LoadAsync(SceneLoadRequest request, IProgress<float> progress = null, CancellationToken ct = default)
        {
            if (request == null || request.Scenes.Count == 0) return;

            if (IsLoading)
            {
                _log?.Warn("Ignored overlapping Scene LoadAsync call while another scene transition is already in progress.", "Scene");
                return;
            }

            IsLoading = true;
            string primary = ResolvePrimaryScene(request, out bool hasSingle);
            ISceneTransition transition = request.SkipDefaultTransition ? null : (request.Transition ?? _defaultTransition);
            bool transitionEntered = false;

            try
            {
                if (transition != null)
                {
                    await transition.OnBeforeLoadAsync(primary, ct);
                    transitionEntered = true;
                    transition.OnProgress(0f);
                }

                if (hasSingle)
                {
                    var activeScene = SceneManager.GetActiveScene();
                    _eventBus?.Publish(new SceneUnloadingEvent(activeScene.name));
                }

                bool deferActivation = request.ActivationGate != null || request.MinDurationSeconds > 0f;
                float startTime = Time.realtimeSinceStartup;
                var ops = new List<AsyncOperation>(request.Scenes.Count);

                for (int i = 0; i < request.Scenes.Count; i++)
                {
                    var entry = request.Scenes[i];
                    var unityMode = entry.Mode == SceneLoadMode.Single ? LoadSceneMode.Single : LoadSceneMode.Additive;
                    var op = SceneManager.LoadSceneAsync(entry.SceneKey, unityMode);
                    if (op == null)
                    {
                        _log?.Error($"Scene '{entry.SceneKey}' could not be loaded. Check Build Settings.", "Scene");
                        continue;
                    }

                    if (deferActivation)
                        op.allowSceneActivation = false;

                    ops.Add(op);
                }

                if (ops.Count == 0) return;

                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    float sum = 0f;
                    bool allReady = true;

                    for (int i = 0; i < ops.Count; i++)
                    {
                        float norm = deferActivation
                            ? Mathf.Clamp01(ops[i].progress / 0.9f)
                            : ops[i].progress;
                        sum += norm;

                        if (deferActivation ? ops[i].progress < 0.9f : !ops[i].isDone)
                            allReady = false;
                    }

                    float elapsed = Time.realtimeSinceStartup - startTime;
                    float loadRatio = sum / ops.Count;
                    float timeRatio = request.MinDurationSeconds > 0f ? Mathf.Clamp01(elapsed / request.MinDurationSeconds) : 1f;
                    float reported = Mathf.Min(loadRatio, timeRatio);

                    progress?.Report(reported);
                    transition?.OnProgress(reported);
                    _eventBus?.Publish(new SceneLoadingEvent(primary, reported));

                    if (allReady && elapsed >= request.MinDurationSeconds)
                        break;

                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
                }

                if (deferActivation)
                {
                    if (request.ActivationGate != null)
                        await request.ActivationGate(ct);

                    for (int i = 0; i < ops.Count; i++)
                        ops[i].allowSceneActivation = true;

                    for (int i = 0; i < ops.Count; i++)
                        await ops[i].ToUniTask(cancellationToken: ct);
                }

                if (!string.IsNullOrEmpty(request.ActiveSceneName))
                    SetActiveScene(request.ActiveSceneName);

                progress?.Report(1f);
                transition?.OnProgress(1f);
                _eventBus?.Publish(new SceneLoadingEvent(primary, 1f));
                _eventBus?.Publish(new SceneLoadedEvent(primary), sticky: true);
            }
            finally
            {
                if (transitionEntered && transition != null)
                {
                    try
                    {
                        await transition.OnAfterLoadAsync(primary, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        _log?.Error($"ISceneTransition.OnAfterLoadAsync failed: {ex}", "Scene");
                    }
                }
                IsLoading = false;
            }
        }

        public async UniTask UnloadAsync(string sceneKey, CancellationToken ct = default)
        {
            var scene = SceneManager.GetSceneByName(sceneKey);
            if (!scene.isLoaded)
            {
                _log?.Warn($"Scene '{sceneKey}' is not loaded.", "Scene");
                return;
            }

            _eventBus?.Publish(new SceneUnloadingEvent(sceneKey));
            var op = SceneManager.UnloadSceneAsync(scene);
            if (op != null)
                await op.ToUniTask(cancellationToken: ct);
        }

        internal static string ResolvePrimaryScene(SceneLoadRequest request, out bool hasSingle)
        {
            string primary = request.Scenes[0].SceneKey;
            hasSingle = false;
            for (int i = 0; i < request.Scenes.Count; i++)
            {
                if (request.Scenes[i].Mode == SceneLoadMode.Single)
                {
                    hasSingle = true;
                    primary = request.Scenes[i].SceneKey;
                    break;
                }
            }
            return primary;
        }
    }

    /// <summary>
    /// Addressables-backed Scene Director for loading local or remote DLC scenes (e.g. Cloudflare R2)
    /// with IsLoading lock, ISceneTransition orchestration, true MinDuration deferral, and active scene switching.
    /// </summary>
    public sealed class AddressablesSceneLoader : ISceneLoader, IDisposable
    {
        private readonly Dictionary<string, AsyncOperationHandle<SceneInstance>> _loadedHandles = new(4);
        private readonly IEventBus _eventBus;
        private readonly ILogService _log;
        private ISceneTransition _defaultTransition;

        public bool IsLoading { get; private set; }
        public string CurrentSceneName => SceneManager.GetActiveScene().name;

        public AddressablesSceneLoader(IEventBus eventBus = null, ILogService log = null, ISceneTransition defaultTransition = null)
        {
            _eventBus = eventBus;
            _log = log;
            _defaultTransition = defaultTransition;
        }

        public void SetDefaultTransition(ISceneTransition transition) => _defaultTransition = transition;

        public void SetActiveScene(string sceneName)
        {
            if (string.IsNullOrEmpty(sceneName)) return;
            var scene = SceneManager.GetSceneByName(sceneName);
            if (scene.IsValid() && scene.isLoaded)
                SceneManager.SetActiveScene(scene);
            else
                _log?.Warn($"Cannot set active scene '{sceneName}' because it is not loaded.", "Scene");
        }

        public UniTask LoadSingleAsync(string sceneKey, float minDuration = 0f, IProgress<float> progress = null, CancellationToken ct = default)
        {
            return LoadAsync(new SceneLoadRequest().Add(sceneKey, SceneLoadMode.Single).WithMinDuration(minDuration), progress, ct);
        }

        public UniTask LoadAdditiveAsync(string sceneKey, IProgress<float> progress = null, CancellationToken ct = default)
        {
            return LoadAsync(new SceneLoadRequest().Add(sceneKey, SceneLoadMode.Additive).WithoutTransition(), progress, ct);
        }

        public UniTask ReloadCurrentAsync(float minDuration = 0f, IProgress<float> progress = null, CancellationToken ct = default)
        {
            string current = CurrentSceneName;
            if (string.IsNullOrEmpty(current)) return UniTask.CompletedTask;
            return LoadSingleAsync(current, minDuration, progress, ct);
        }

        public async UniTask LoadAsync(SceneLoadRequest request, IProgress<float> progress = null, CancellationToken ct = default)
        {
            if (request == null || request.Scenes.Count == 0) return;

            if (IsLoading)
            {
                _log?.Warn("Ignored overlapping Addressables Scene LoadAsync call while another transition is in progress.", "Scene");
                return;
            }

            IsLoading = true;
            string primary = UnitySceneLoader.ResolvePrimaryScene(request, out bool hasSingle);
            ISceneTransition transition = request.SkipDefaultTransition ? null : (request.Transition ?? _defaultTransition);
            bool transitionEntered = false;

            try
            {
                if (transition != null)
                {
                    await transition.OnBeforeLoadAsync(primary, ct);
                    transitionEntered = true;
                    transition.OnProgress(0f);
                }

                if (hasSingle)
                {
                    var activeScene = SceneManager.GetActiveScene();
                    _eventBus?.Publish(new SceneUnloadingEvent(activeScene.name));
                    _loadedHandles.Clear();
                }

                float startTime = Time.realtimeSinceStartup;
                bool deferActivation = request.ActivationGate != null || request.MinDurationSeconds > 0f;
                bool activateOnLoad = !deferActivation;
                var handles = new List<(string Key, AsyncOperationHandle<SceneInstance> Handle)>(request.Scenes.Count);

                for (int i = 0; i < request.Scenes.Count; i++)
                {
                    var entry = request.Scenes[i];
                    var unityMode = entry.Mode == SceneLoadMode.Single ? LoadSceneMode.Single : LoadSceneMode.Additive;
                    var op = Addressables.LoadSceneAsync(entry.SceneKey, unityMode, activateOnLoad: activateOnLoad);
                    handles.Add((entry.SceneKey, op));
                }

                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    float sum = 0f;
                    bool allDone = true;

                    for (int i = 0; i < handles.Count; i++)
                    {
                        sum += handles[i].Handle.PercentComplete;
                        if (!handles[i].Handle.IsDone) allDone = false;
                    }

                    float elapsed = Time.realtimeSinceStartup - startTime;
                    float loadRatio = sum / handles.Count;
                    float timeRatio = request.MinDurationSeconds > 0f ? Mathf.Clamp01(elapsed / request.MinDurationSeconds) : 1f;
                    float reported = Mathf.Min(loadRatio, timeRatio);

                    progress?.Report(reported);
                    transition?.OnProgress(reported);
                    _eventBus?.Publish(new SceneLoadingEvent(primary, reported));

                    if (allDone && elapsed >= request.MinDurationSeconds)
                        break;

                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
                }

                if (deferActivation)
                {
                    if (request.ActivationGate != null)
                        await request.ActivationGate(ct);

                    for (int i = 0; i < handles.Count; i++)
                    {
                        if (handles[i].Handle.Status == AsyncOperationStatus.Succeeded)
                            await handles[i].Handle.Result.ActivateAsync().ToUniTask(cancellationToken: ct);
                    }
                }

                for (int i = 0; i < handles.Count; i++)
                {
                    if (handles[i].Handle.Status == AsyncOperationStatus.Succeeded)
                        _loadedHandles[handles[i].Key] = handles[i].Handle;
                    else
                        _log?.Error($"Addressables scene '{handles[i].Key}' failed to load.", "Scene");
                }

                if (!string.IsNullOrEmpty(request.ActiveSceneName))
                    SetActiveScene(request.ActiveSceneName);

                progress?.Report(1f);
                transition?.OnProgress(1f);
                _eventBus?.Publish(new SceneLoadingEvent(primary, 1f));
                _eventBus?.Publish(new SceneLoadedEvent(primary), sticky: true);
            }
            finally
            {
                if (transitionEntered && transition != null)
                {
                    try
                    {
                        await transition.OnAfterLoadAsync(primary, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        _log?.Error($"ISceneTransition.OnAfterLoadAsync failed: {ex}", "Scene");
                    }
                }
                IsLoading = false;
            }
        }

        public async UniTask UnloadAsync(string sceneKey, CancellationToken ct = default)
        {
            if (!_loadedHandles.TryGetValue(sceneKey, out var handle))
            {
                _log?.Warn($"Addressables scene '{sceneKey}' is not tracked as loaded.", "Scene");
                return;
            }

            _loadedHandles.Remove(sceneKey);
            _eventBus?.Publish(new SceneUnloadingEvent(sceneKey));

            if (handle.IsValid())
            {
                var unloadOp = Addressables.UnloadSceneAsync(handle, autoReleaseHandle: true);
                while (!unloadOp.IsDone)
                {
                    ct.ThrowIfCancellationRequested();
                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
                }
            }
        }

        public void Dispose() => _loadedHandles.Clear();
    }

    public sealed class SceneModuleInstaller : IModuleInstaller
    {
        private readonly bool _useAddressables;
        private readonly ISceneTransition _defaultTransition;

        public SceneModuleInstaller(bool useAddressables = false, ISceneTransition defaultTransition = null)
        {
            _useAddressables = useAddressables;
            _defaultTransition = defaultTransition;
        }

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<ISceneLoader>(scope =>
            {
                scope.TryResolve<IEventBus>(out var bus);
                scope.TryResolve<ILogService>(out var log);
                scope.TryResolve<ISceneTransition>(out var registeredTransition);
                var effectiveTransition = _defaultTransition ?? registeredTransition;
                return _useAddressables
                    ? new AddressablesSceneLoader(bus, log, effectiveTransition)
                    : new UnitySceneLoader(bus, log, effectiveTransition);
            });
        }
    }
}
