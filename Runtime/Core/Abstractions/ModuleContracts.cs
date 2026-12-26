using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Abstractions
{
    // ===========================
    // 1. ASSETS & ASSET SCOPE
    // ===========================
    public readonly struct AssetHandle<T> : IDisposable where T : UnityEngine.Object
    {
        public readonly T Asset;
        private readonly Action _releaseAction;

        public bool IsValid => Asset != null;

        public AssetHandle(T asset, Action releaseAction)
        {
            Asset = asset;
            _releaseAction = releaseAction;
        }

        public void Dispose() => _releaseAction?.Invoke();
    }

    public interface IAssetProvider : IDisposable
    {
        UniTask<AssetHandle<T>> LoadAsync<T>(string key, CancellationToken ct = default) where T : UnityEngine.Object;
        AssetHandle<T> LoadSync<T>(string key) where T : UnityEngine.Object;
        bool TryGetCached<T>(string key, out T asset) where T : UnityEngine.Object;
        UniTask<bool> ExistsAsync(string key, CancellationToken ct = default);

        UniTask<IReadOnlyList<AssetHandle<T>>> LoadByLabelAsync<T>(string label, CancellationToken ct = default) where T : UnityEngine.Object;
        UniTask PreloadAsync<T>(IEnumerable<string> keys, CancellationToken ct = default) where T : UnityEngine.Object;
        void ReleasePreloaded();

        /// <summary>Bytes still to download; 0 when cached or when the key does not exist. Throws when the size cannot be read.</summary>
        UniTask<long> GetDownloadSizeAsync(string keyOrLabel, CancellationToken ct = default);
        /// <summary>Throws when the download fails or the key does not exist; returning normally means the content is on the device.</summary>
        UniTask DownloadDependenciesAsync(string keyOrLabel, IProgress<float> progress = null, CancellationToken ct = default);
        UniTask<int> UpdateCatalogsAsync(CancellationToken ct = default);

        UniTask<GameObject> InstantiateAsync(string key, Transform parent = null, CancellationToken ct = default);
        UniTask<GameObject> InstantiateAsync(string key, Vector3 position, Quaternion rotation, Transform parent = null, CancellationToken ct = default);
        UniTask<TComponent> InstantiateAsync<TComponent>(string key, Transform parent = null, CancellationToken ct = default) where TComponent : Component;
        UniTask<TComponent> InstantiateAsync<TComponent>(string key, Vector3 position, Quaternion rotation, Transform parent = null, CancellationToken ct = default) where TComponent : Component;
        void ReleaseInstance(GameObject instance);

        IAssetScope CreateScope();
    }

    /// <summary>
    /// Scoped asset tracker attached to a SceneScope, ViewScope, or created via Core.Assets.CreateScope().
    /// Automatically releases every loaded handle and instantiated GameObject when Disposed.
    /// </summary>
    public interface IAssetScope : IDisposable
    {
        UniTask<T> LoadAsync<T>(string key, CancellationToken ct = default) where T : UnityEngine.Object;
        T LoadSync<T>(string key) where T : UnityEngine.Object;
        UniTask<GameObject> InstantiateAsync(string key, Transform parent = null, CancellationToken ct = default);
        UniTask<GameObject> InstantiateAsync(string key, Vector3 position, Quaternion rotation, Transform parent = null, CancellationToken ct = default);
        UniTask<TComponent> InstantiateAsync<TComponent>(string key, Transform parent = null, CancellationToken ct = default) where TComponent : Component;
        UniTask<TComponent> InstantiateAsync<TComponent>(string key, Vector3 position, Quaternion rotation, Transform parent = null, CancellationToken ct = default) where TComponent : Component;
        void Track(IDisposable handle);
        void ReleaseAll();
    }

    // ===========================
    // 2. MASTER DATA / CONFIG
    // ===========================
    public interface IConfigRecord<out TId>
    {
        TId Id { get; }
    }

    /// <summary>
    /// Read-only static configuration repository (Items, Skills, Quests, Stages), separated from mutable player SaveData.
    /// </summary>
    public interface IConfigRepository<TId, TConfig> where TConfig : IConfigRecord<TId>
    {
        int Count { get; }
        bool TryGet(TId id, out TConfig config);
        TConfig GetOrThrow(TId id);
        IReadOnlyCollection<TConfig> GetAll();
    }
}
