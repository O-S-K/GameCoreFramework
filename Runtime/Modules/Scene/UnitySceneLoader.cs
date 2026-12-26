using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;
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
            AsyncOperation heldOp = null;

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

                    // Unity runs scene loads one after another: holding the first one also holds all the others.
                    if (deferActivation && heldOp == null)
                    {
                        op.allowSceneActivation = false;
                        heldOp = op;
                    }

                    ops.Add(op);
                }

                if (ops.Count == 0) return;

                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    float sum = 0f;
                    bool allReady = true;

                    if (heldOp != null)
                    {
                        sum = Mathf.Clamp01(heldOp.progress / 0.9f);
                        allReady = heldOp.progress >= 0.9f;
                    }
                    else
                    {
                        for (int i = 0; i < ops.Count; i++)
                        {
                            sum += ops[i].progress;
                            if (!ops[i].isDone) allReady = false;
                        }
                    }

                    float elapsed = Time.realtimeSinceStartup - startTime;
                    float loadRatio = heldOp != null ? sum : sum / ops.Count;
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

                    heldOp.allowSceneActivation = true;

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
                // Unity cannot cancel a scene load, and one left on hold blocks every load after it.
                if (heldOp != null) heldOp.allowSceneActivation = true;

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
}
