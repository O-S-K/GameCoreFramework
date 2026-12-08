using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace GameCore.Kernel
{
    /// <summary>
    /// Optional per-scene child scope. Services registered here resolve dependencies from RootScope
    /// and are automatically disposed when the scene unloads.
    /// </summary>
    public abstract class SceneScopeBootstrapper : MonoBehaviour
    {
        private ServiceContainer _sceneScope;
        private CancellationTokenSource _sceneCts;

        public IServiceScope Scope => _sceneScope;
        public CancellationToken SceneCancellationToken => _sceneCts?.Token ?? CancellationToken.None;

        protected virtual void Start()
        {
            if (GameCoreContext.Root == null)
            {
                Debug.LogError($"[{GetType().Name}] GameCoreContext.Root is null. Ensure an AppBootstrapper exists before loading this scene.");
                return;
            }

            _sceneCts = new CancellationTokenSource();
            _sceneScope = GameCoreContext.Root.CreateChildScope();
            ConfigureScene(_sceneScope);
            InitSceneAsync(_sceneCts.Token).Forget();
        }

        private async UniTaskVoid InitSceneAsync(CancellationToken ct)
        {
            try
            {
                await _sceneScope.InitializeAsync(ct);
                await OnSceneReadyAsync(_sceneScope, ct);
            }
            catch (OperationCanceledException)
            {
                // Scene unloaded during init
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }

        protected abstract void ConfigureScene(ServiceContainer container);

        protected virtual UniTask OnSceneReadyAsync(IServiceScope scope, CancellationToken ct) => UniTask.CompletedTask;

        protected virtual void OnDestroy()
        {
            if (_sceneCts != null)
            {
                _sceneCts.Cancel();
                _sceneCts.Dispose();
                _sceneCts = null;
            }

            _sceneScope?.Dispose();
            _sceneScope = null;
        }
    }
}
