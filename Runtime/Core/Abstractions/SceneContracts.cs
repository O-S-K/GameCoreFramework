using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Abstractions
{
    // ===========================
    // 5. SCENE LOADING
    // ===========================
    public enum SceneLoadMode : byte
    {
        Single = 0,
        Additive = 1
    }

    public readonly struct SceneLoadEntry
    {
        public readonly string SceneKey;
        public readonly SceneLoadMode Mode;

        public SceneLoadEntry(string sceneKey, SceneLoadMode mode = SceneLoadMode.Single)
        {
            SceneKey = sceneKey;
            Mode = mode;
        }
    }

    /// <summary>
    /// Optional Scene Director transition hook (e.g. Fade-to-Black, Loading Screen UI, Curtain Animation).
    /// Set globally via Core.Scene.SetDefaultTransition(...) or per-call via SceneLoadRequest.WithTransition(...).
    /// </summary>
    public interface ISceneTransition
    {
        UniTask OnBeforeLoadAsync(string targetScene, CancellationToken ct);
        void OnProgress(float progress);
        UniTask OnAfterLoadAsync(string targetScene, CancellationToken ct);
    }

    public sealed class SceneLoadRequest
    {
        public readonly List<SceneLoadEntry> Scenes = new(2);
        public float MinDurationSeconds;
        public Func<CancellationToken, UniTask> ActivationGate;
        public ISceneTransition Transition;
        public bool SkipDefaultTransition;
        public string ActiveSceneName;

        public SceneLoadRequest Add(string sceneKey, SceneLoadMode mode = SceneLoadMode.Single)
        {
            Scenes.Add(new SceneLoadEntry(sceneKey, mode));
            return this;
        }

        public SceneLoadRequest WithMinDuration(float seconds)
        {
            MinDurationSeconds = Mathf.Max(0f, seconds);
            return this;
        }

        public SceneLoadRequest WithActivationGate(Func<CancellationToken, UniTask> gate)
        {
            ActivationGate = gate;
            return this;
        }

        public SceneLoadRequest WithTransition(ISceneTransition transition)
        {
            Transition = transition;
            SkipDefaultTransition = false;
            return this;
        }

        public SceneLoadRequest WithoutTransition()
        {
            Transition = null;
            SkipDefaultTransition = true;
            return this;
        }

        public SceneLoadRequest WithActiveScene(string sceneName)
        {
            ActiveSceneName = sceneName;
            return this;
        }
    }

    public readonly struct SceneUnloadingEvent : IEvent
    {
        public readonly string SceneName;
        public SceneUnloadingEvent(string sceneName) => SceneName = sceneName;
    }

    public readonly struct SceneLoadingEvent : IEvent
    {
        public readonly string PrimaryScene;
        public readonly float Progress;
        public SceneLoadingEvent(string primaryScene, float progress)
        {
            PrimaryScene = primaryScene;
            Progress = progress;
        }
    }

    public readonly struct SceneLoadedEvent : IEvent
    {
        public readonly string PrimaryScene;
        public SceneLoadedEvent(string primaryScene) => PrimaryScene = primaryScene;
    }

    public interface ISceneLoader
    {
        bool IsLoading { get; }
        string CurrentSceneName { get; }

        void SetDefaultTransition(ISceneTransition transition);
        void SetActiveScene(string sceneName);

        UniTask LoadAsync(SceneLoadRequest request, IProgress<float> progress = null, CancellationToken ct = default);
        UniTask LoadSingleAsync(string sceneKey, float minDuration = 0f, IProgress<float> progress = null, CancellationToken ct = default);
        UniTask LoadAdditiveAsync(string sceneKey, IProgress<float> progress = null, CancellationToken ct = default);
        UniTask ReloadCurrentAsync(float minDuration = 0f, IProgress<float> progress = null, CancellationToken ct = default);
        UniTask UnloadAsync(string sceneKey, CancellationToken ct = default);
    }
}
