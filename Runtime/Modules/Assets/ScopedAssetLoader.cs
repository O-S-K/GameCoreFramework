using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Assets
{
    /// <summary>
    /// Scoped asset tracker: bind to a SceneScope, ViewPresenter, or local using-block via Core.Assets.CreateScope()
    /// so every asset loaded is guaranteed to release on Dispose.
    /// </summary>
    public sealed class ScopedAssetLoader : IAssetScope
    {
        private readonly IAssetProvider _provider;
        private readonly List<IDisposable> _handles = new(16);
        private readonly List<GameObject> _instances = new(8);
        private bool _disposed;

        public ScopedAssetLoader(IAssetProvider provider)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        }

        public async UniTask<T> LoadAsync<T>(string key, CancellationToken ct = default) where T : UnityEngine.Object
        {
            var handle = await _provider.LoadAsync<T>(key, ct);
            if (_disposed)
            {
                handle.Dispose();
                return null;
            }

            if (handle.IsValid)
                _handles.Add(handle);
            return handle.Asset;
        }

        public T LoadSync<T>(string key) where T : UnityEngine.Object
        {
            if (_disposed) return null;
            var handle = _provider.LoadSync<T>(key);
            if (handle.IsValid)
                _handles.Add(handle);
            return handle.Asset;
        }

        public async UniTask<GameObject> InstantiateAsync(string key, Transform parent = null, CancellationToken ct = default)
        {
            var go = await _provider.InstantiateAsync(key, parent, ct);
            return TrackInstanceOrRelease(go);
        }

        public async UniTask<GameObject> InstantiateAsync(string key, Vector3 position, Quaternion rotation, Transform parent = null, CancellationToken ct = default)
        {
            var go = await _provider.InstantiateAsync(key, position, rotation, parent, ct);
            return TrackInstanceOrRelease(go);
        }

        public async UniTask<TComponent> InstantiateAsync<TComponent>(string key, Transform parent = null, CancellationToken ct = default)
            where TComponent : Component
        {
            var comp = await _provider.InstantiateAsync<TComponent>(key, parent, ct);
            if (comp == null) return null;
            return TrackInstanceOrRelease(comp.gameObject) != null ? comp : null;
        }

        public async UniTask<TComponent> InstantiateAsync<TComponent>(string key, Vector3 position, Quaternion rotation, Transform parent = null, CancellationToken ct = default)
            where TComponent : Component
        {
            var comp = await _provider.InstantiateAsync<TComponent>(key, position, rotation, parent, ct);
            if (comp == null) return null;
            return TrackInstanceOrRelease(comp.gameObject) != null ? comp : null;
        }

        public void Track(IDisposable handle)
        {
            if (handle == null) return;
            if (_disposed) { handle.Dispose(); return; }
            _handles.Add(handle);
        }

        public void ReleaseAll()
        {
            for (int i = _instances.Count - 1; i >= 0; i--)
            {
                if (_instances[i] != null)
                    _provider.ReleaseInstance(_instances[i]);
            }
            _instances.Clear();

            for (int i = _handles.Count - 1; i >= 0; i--)
                _handles[i].Dispose();
            _handles.Clear();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseAll();
        }

        private GameObject TrackInstanceOrRelease(GameObject go)
        {
            if (go == null) return null;
            if (_disposed)
            {
                _provider.ReleaseInstance(go);
                return null;
            }
            _instances.Add(go);
            return go;
        }
    }
}
