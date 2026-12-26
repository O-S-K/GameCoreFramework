#if GAMECORE_ADDRESSABLES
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
            (string Key, AsyncOperationHandle<SceneInstance> Handle)? held = null;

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
                var handles = new List<(string Key, AsyncOperationHandle<SceneInstance> Handle)>(request.Scenes.Count);

                // A scene on hold blocks every load after it, so with deferral the other scenes start once the first is active.
                int startCount = deferActivation ? 1 : request.Scenes.Count;
                for (int i = 0; i < startCount; i++)
                    handles.Add(StartLoad(request.Scenes[i], activateOnLoad: !deferActivation));
                if (deferActivation) held = handles[0];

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

                    held = null;
                    if (handles[0].Handle.Status == AsyncOperationStatus.Succeeded)
                        await handles[0].Handle.Result.ActivateAsync().ToUniTask(cancellationToken: ct);

                    for (int i = 1; i < request.Scenes.Count; i++)
                        handles.Add(StartLoad(request.Scenes[i], activateOnLoad: true));
                    for (int i = 1; i < handles.Count; i++)
                    {
                        while (!handles[i].Handle.IsDone)
                            await UniTask.Yield(PlayerLoopTiming.Update, ct);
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
                if (held.HasValue) ActivateWhenLoaded(held.Value.Key, held.Value.Handle);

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

        private static (string Key, AsyncOperationHandle<SceneInstance> Handle) StartLoad(SceneLoadEntry entry, bool activateOnLoad)
        {
            var unityMode = entry.Mode == SceneLoadMode.Single ? LoadSceneMode.Single : LoadSceneMode.Additive;
            return (entry.SceneKey, Addressables.LoadSceneAsync(entry.SceneKey, unityMode, activateOnLoad: activateOnLoad));
        }

        // After a cancel: Unity cannot cancel a scene load, and one left on hold blocks every load after it.
        private void ActivateWhenLoaded(string key, AsyncOperationHandle<SceneInstance> handle)
        {
            handle.Completed += h =>
            {
                if (h.Status != AsyncOperationStatus.Succeeded) return;
                _loadedHandles[key] = h;
                h.Result.ActivateAsync();
            };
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
}
#endif
