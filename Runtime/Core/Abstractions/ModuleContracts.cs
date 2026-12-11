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

        UniTask<long> GetDownloadSizeAsync(string keyOrLabel, CancellationToken ct = default);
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

    // ===========================
    // 3. POOLING
    // ===========================
    public interface IPoolable
    {
        void OnSpawned();
        void OnDespawned();
    }

    public enum PoolLimitMode : byte
    {
        Expand = 0,
        RecycleOldest = 1,
        ReturnNull = 2
    }

    public readonly struct PoolStats
    {
        public readonly string Group;
        public readonly int ActiveCount;
        public readonly int InactiveCount;
        public readonly int TotalCount;

        public PoolStats(string group, int activeCount, int inactiveCount)
        {
            Group = group;
            ActiveCount = activeCount;
            InactiveCount = inactiveCount;
            TotalCount = activeCount + inactiveCount;
        }
    }

    public readonly struct PoolEntryStats
    {
        public readonly string Name;
        public readonly string Group;
        public readonly int ActiveCount;
        public readonly int InactiveCount;
        public readonly int TotalCount;
        public readonly int PeakActiveCount;

        public PoolEntryStats(string name, string group, int activeCount, int inactiveCount, int peakActiveCount)
        {
            Name = name;
            Group = group;
            ActiveCount = activeCount;
            InactiveCount = inactiveCount;
            TotalCount = activeCount + inactiveCount;
            PeakActiveCount = peakActiveCount;
        }
    }

    public interface IPrefabPoolService : IDisposable
    {
        // Sync prefab-direct APIs (0 async overhead)
        void Prewarm(GameObject prefab, int count, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand);
        void Prewarm(string poolKey, GameObject prefab, int count, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand);
        void RegisterKey(string poolKey, GameObject prefab, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand);

        GameObject Spawn(GameObject prefab);
        GameObject Spawn(GameObject prefab, Vector3 position);
        GameObject Spawn(GameObject prefab, Transform parent);
        GameObject Spawn(GameObject prefab, Vector3 position, Quaternion rotation, Transform parent = null, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand);

        TComponent Spawn<TComponent>(TComponent prefab) where TComponent : Component;
        TComponent Spawn<TComponent>(TComponent prefab, Vector3 position) where TComponent : Component;
        TComponent Spawn<TComponent>(TComponent prefab, Transform parent) where TComponent : Component;
        TComponent Spawn<TComponent>(TComponent prefab, Vector3 position, Quaternion rotation, Transform parent = null, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand) where TComponent : Component;

        // Sync key-based APIs (for prefabs registered via PoolCatalogSO or RegisterKey / Prewarm)
        GameObject Spawn(string poolKey);
        GameObject Spawn(string poolKey, Vector3 position);
        GameObject Spawn(string poolKey, Transform parent);
        GameObject Spawn(string poolKey, Vector3 position, Quaternion rotation, Transform parent = null);

        TComponent Spawn<TComponent>(string poolKey) where TComponent : Component;
        TComponent Spawn<TComponent>(string poolKey, Vector3 position) where TComponent : Component;
        TComponent Spawn<TComponent>(string poolKey, Transform parent) where TComponent : Component;
        TComponent Spawn<TComponent>(string poolKey, Vector3 position, Quaternion rotation, Transform parent = null) where TComponent : Component;

        // Async Addressables/IAssetProvider APIs
        UniTask PrewarmAsync(string assetKey, int count, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand, int itemsPerFrame = 0, CancellationToken ct = default);
        UniTask<GameObject> SpawnAsync(string assetKey, Vector3 position, Quaternion rotation, Transform parent = null, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand, CancellationToken ct = default);
        UniTask<TComponent> SpawnAsync<TComponent>(string assetKey, Vector3 position, Quaternion rotation, Transform parent = null, string group = "Default", int maxSize = 0, PoolLimitMode limitMode = PoolLimitMode.Expand, CancellationToken ct = default) where TComponent : Component;

        // Despawn, Query & Group Cleanup
        void Despawn(GameObject instance);
        void Despawn(Component component);
        void DespawnAfter(GameObject instance, float delaySeconds);
        void DespawnAfter(Component component, float delaySeconds);
        void DespawnGroup(string group);
        void DespawnAll();
        void ClearGroup(string group);
        void RegisterSceneBoundGroup(string group);

        bool IsSpawned(GameObject instance);
        bool IsSpawned(Component component);
        bool TryGetStats(GameObject prefab, out PoolStats stats);
        bool TryGetStats(string poolKey, out PoolStats stats);
        IReadOnlyList<PoolEntryStats> GetAllStats();
    }

    // ===========================
    // 4. STORAGE (SAVE / LOAD)
    // ===========================
    public enum StorageFormat : byte
    {
        Json = 0,
        Xml = 1,
        RawText = 2,
        Binary = 3
    }

    public enum StorageLocation : byte
    {
        PersistentData = 0,
        TemporaryCache = 1,
        StreamingAssets = 2,
        DataPath = 3,
        CustomPath = 4,
        PlayerPrefs = 5
    }

    public struct StorageOptions
    {
        public StorageFormat Format;
        public StorageLocation Location;
        public string SubFolder;
        public string CustomRootPath;
        public bool Encrypt;
        public bool Compress;
        public bool KeepBackup;

        public static StorageOptions Default => new()
        {
            Format = StorageFormat.Json,
            Location = StorageLocation.PersistentData,
            SubFolder = "Saves",
            Encrypt = false,
            Compress = false,
            KeepBackup = true
        };

        public static StorageOptions Secure(string subFolder = "Saves", bool compress = true) => new()
        {
            Format = StorageFormat.Json,
            Location = StorageLocation.PersistentData,
            SubFolder = subFolder,
            Encrypt = true,
            Compress = compress,
            KeepBackup = true
        };

        public static StorageOptions Prefs(bool encrypt = false) => new()
        {
            Format = StorageFormat.Json,
            Location = StorageLocation.PlayerPrefs,
            Encrypt = encrypt,
            Compress = false,
            KeepBackup = false
        };

        public static StorageOptions Cache(string subFolder = "Cache", bool compress = false) => new()
        {
            Format = StorageFormat.Json,
            Location = StorageLocation.TemporaryCache,
            SubFolder = subFolder,
            Encrypt = false,
            Compress = compress,
            KeepBackup = false
        };

        public static StorageOptions Slot(int slotIndex, bool encrypt = true, bool compress = true) => new()
        {
            Format = StorageFormat.Json,
            Location = StorageLocation.PersistentData,
            SubFolder = $"Slot_{slotIndex}",
            Encrypt = encrypt,
            Compress = compress,
            KeepBackup = true
        };

        public static StorageOptions Custom(string customRootPath, StorageFormat format = StorageFormat.Json, bool encrypt = false) => new()
        {
            Format = format,
            Location = StorageLocation.CustomPath,
            CustomRootPath = customRootPath,
            Encrypt = encrypt,
            Compress = false,
            KeepBackup = true
        };
    }

    public interface ISerializer
    {
        StorageFormat Format { get; }
        byte[] Serialize<T>(T data);
        T Deserialize<T>(byte[] bytes);
    }

    public interface ICompressor
    {
        byte[] Compress(byte[] rawBytes);
        byte[] Decompress(byte[] compressedBytes);
    }

    public interface IEncryptor
    {
        byte[] Encrypt(byte[] plainBytes);
        byte[] Decrypt(byte[] cipherBytes);
    }

    public interface IStorageBackend
    {
        bool Supports(StorageLocation location);
        void WriteBytes(string key, byte[] data, StorageOptions options);
        byte[] ReadBytes(string key, StorageOptions options);
        UniTask WriteBytesAsync(string key, byte[] data, StorageOptions options, CancellationToken ct = default);
        UniTask<byte[]> ReadBytesAsync(string key, StorageOptions options, CancellationToken ct = default);
        bool Exists(string key, StorageOptions options);
        void Delete(string key, StorageOptions options);
        void DeleteAll(StorageOptions options);
        string[] ListKeys(StorageOptions options);
        void CleanupTempFiles(StorageOptions options);
    }

    public interface IVersionedData
    {
        int SchemaVersion { get; set; }
    }

    public interface IStorageService
    {
        StorageOptions DefaultOptions { get; set; }
        void RegisterSerializer(ISerializer serializer);
        void RegisterBackend(IStorageBackend backend);

        bool Save<T>(string key, T data, StorageOptions? options = null);
        T Load<T>(string key, T defaultValue = default, StorageOptions? options = null);
        bool TryLoad<T>(string key, out T data, StorageOptions? options = null);

        UniTask<bool> SaveAsync<T>(string key, T data, StorageOptions? options = null, CancellationToken ct = default);
        UniTask<T> LoadAsync<T>(string key, T defaultValue = default, StorageOptions? options = null, CancellationToken ct = default);
        UniTask<(bool found, T data)> TryLoadAsync<T>(string key, StorageOptions? options = null, CancellationToken ct = default);

        bool Exists(string key, StorageOptions? options = null);
        void Delete(string key, StorageOptions? options = null);
        void DeleteAll(StorageOptions? options = null);
        string[] ListKeys(StorageOptions? options = null);

        /// <summary>Export raw stored bytes (already compressed/encrypted if enabled) for Cloud Save upload (e.g. Cloudflare Workers / PlayFab).</summary>
        byte[] ExportRawBytes(string key, StorageOptions? options = null);
        /// <summary>Import raw bytes downloaded from Cloud Save directly into local storage.</summary>
        bool ImportRawBytes(string key, byte[] rawBytes, StorageOptions? options = null);
    }

    public interface IAutoSaveService : IDisposable
    {
        /// <summary>Registers a reusable save source once so subsequent <see cref="MarkDirty(string, float?)"/> calls allocate 0 bytes.</summary>
        void RegisterSource<T>(string key, Func<T> dataSnapshotProvider, StorageOptions? options = null, float defaultDebounceSeconds = 1.5f);
        /// <summary>Zero-GC dirty trigger for a source previously registered via <see cref="RegisterSource{T}"/>.</summary>
        void MarkDirty(string key, float? debounceSeconds = null);
        void MarkDirty<T>(string key, Func<T> dataSnapshotProvider, StorageOptions? options = null, float debounceSeconds = 1.5f);
        UniTask FlushAllAsync(CancellationToken ct = default);
        void FlushAllImmediate();
    }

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

    // ===========================
    // 6. UI (MULTI-CANVAS + MVP)
    // ===========================
    public enum UILayer : byte
    {
        Background = 0,
        Screen = 1,
        Popup = 2,
        Toast = 3,
        Overlay = 4,
        Blocker = 5
    }

    public enum ViewClosePolicy : byte
    {
        HideAndCache = 0,
        CanvasToggle = 1,
        DestroyAndRelease = 2
    }

    [Serializable]
    public struct UIRootConfig
    {
        public RenderMode RenderMode;
        public Camera UICamera;
        public Vector2 ReferenceResolution;
        /// <summary>
        /// Adaptive 0/1 scaling rule (NEVER 0.5): automatically switches between 0 (Match Width) and 1 (Match Height)
        /// based on screen aspect ratio vs reference aspect ratio, including iPad / Tablet 4:3 detection.
        /// </summary>
        public bool AdaptiveMatch01;
        /// <summary>Fallback match when AdaptiveMatch01 is false (strictly 0 or 1).</summary>
        public float FixedMatch01;
        public float PlaneDistance;

        public static UIRootConfig PortraitOverlay => new()
        {
            RenderMode = RenderMode.ScreenSpaceOverlay,
            ReferenceResolution = new Vector2(1080f, 1920f),
            AdaptiveMatch01 = true,
            FixedMatch01 = 0f,
            PlaneDistance = 100f
        };

        public static UIRootConfig LandscapeOverlay => new()
        {
            RenderMode = RenderMode.ScreenSpaceOverlay,
            ReferenceResolution = new Vector2(1920f, 1080f),
            AdaptiveMatch01 = true,
            FixedMatch01 = 1f,
            PlaneDistance = 100f
        };

        /// <summary>
        /// Computes strictly 0f (Match Width) or 1f (Match Height) with iPad / Tablet 4:3 support.
        /// Portrait (ref 9:16): Tall phone -> 0 (Match Width), iPad/Tablet (4:3) -> 1 (Match Height).
        /// Landscape (ref 16:9): Wide phone -> 1 (Match Height), iPad/Tablet (4:3) -> 0 (Match Width).
        /// </summary>
        public float ComputeStrictMatch(int screenWidth, int screenHeight, out bool isTabletOrIPad)
        {
            float w = Mathf.Max(1, screenWidth);
            float h = Mathf.Max(1, screenHeight);
            float screenAspect = w / h;

            Vector2 refRes = ReferenceResolution != Vector2.zero ? ReferenceResolution : new Vector2(1080f, 1920f);
            float refAspect = refRes.x / Mathf.Max(1f, refRes.y);
            bool isPortraitRef = refRes.y >= refRes.x;

            // Detect iPad / Tablet aspect ratios (typically 4:3 = 1.333 or 3:4 = 0.75, or closer to square than 16:10)
            float longOverShort = Mathf.Max(w, h) / Mathf.Min(w, h);
            isTabletOrIPad = longOverShort <= 1.55f;

            if (!AdaptiveMatch01)
                return FixedMatch01 >= 0.5f ? 1f : 0f;

            if (isPortraitRef)
            {
                // Portrait: tall phones (aspect <= refAspect) match Width (0); iPad/tablets (aspect > refAspect) match Height (1)
                return (isTabletOrIPad || screenAspect > refAspect + 0.01f) ? 1f : 0f;
            }
            else
            {
                // Landscape: wide phones (aspect >= refAspect) match Height (1); iPad/tablets (aspect < refAspect) match Width (0)
                return (isTabletOrIPad || screenAspect < refAspect - 0.01f) ? 0f : 1f;
            }
        }
    }

    public struct UIOpenOptions
    {
        public bool HidePreviousOnSameLayer;
        public bool PushToHistory;
        public bool BlockInputDuringTransition;

        public static UIOpenOptions Default => new()
        {
            HidePreviousOnSameLayer = false,
            PushToHistory = true,
            BlockInputDuringTransition = true
        };
    }

    public interface IUITransition
    {
        UniTask PlayShowAsync(GameObject viewObject, CancellationToken ct);
        UniTask PlayHideAsync(GameObject viewObject, CancellationToken ct);
    }

    public interface IBackHandler
    {
        /// <summary>Return true if this view consumed the back action.</summary>
        bool HandleBack();
    }

    public interface IUIView
    {
        UILayer Layer { get; }
        ViewClosePolicy ClosePolicy { get; }
        bool IsSceneBound { get; }
        bool IsVisible { get; }
        bool UseBackdrop { get; }
        bool CloseOnBackdropClick { get; }
        Color BackdropColor { get; }
        IUITransition CustomTransition { get; }
        UniTask ShowAsync(object model, CancellationToken ct);
        UniTask HideAsync(CancellationToken ct);
    }

    public interface IUIPresenter : IDisposable
    {
        UniTask AttachAndOpenAsync(IUIView view, object model, IAssetScope viewAssets, CancellationToken viewToken);
        void DetachAndClose();
    }

    public interface IUIService : IDisposable
    {
        int PendingPopupCount { get; }

        /// <summary>One-line auto-wired MVP Presenter binding (resolves constructor dependencies automatically).</summary>
        void BindPresenter<TView, TPresenter>()
            where TView : Component, IUIView
            where TPresenter : class, IUIPresenter;

        void RegisterPresenterFactory<TView>(Func<IServiceScope, IUIPresenter> factory) where TView : Component, IUIView;

        // Fire-and-forget shorthands (no .Forget() boilerplate needed for UI button callbacks)
        void Open<TView>(object model = null, UIOpenOptions? options = null) where TView : Component, IUIView;
        void Close<TView>() where TView : Component, IUIView;
        void CloseTop(UILayer layer = UILayer.Popup);

        // Async navigation & popup queue
        UniTask PreloadAsync<TView>(CancellationToken ct = default) where TView : Component, IUIView;
        UniTask<TView> OpenAsync<TView>(object model = null, UIOpenOptions? options = null, CancellationToken ct = default)
            where TView : Component, IUIView;

        UniTask EnqueueAsync<TView>(object model = null, int priority = 0, UIOpenOptions? options = null, CancellationToken ct = default)
            where TView : Component, IUIView;

        UniTask CloseAsync<TView>(CancellationToken ct = default) where TView : Component, IUIView;
        UniTask CloseTopAsync(UILayer layer = UILayer.Popup, CancellationToken ct = default);
        UniTask CloseAllAsync(UILayer? layer = null, CancellationToken ct = default);
        UniTask<bool> GoBackAsync(CancellationToken ct = default);
        void ClearPopupQueue();

        TView Get<TView>() where TView : Component, IUIView;
        bool TryGet<TView>(out TView view) where TView : Component, IUIView;
        bool IsOpen<TView>() where TView : Component, IUIView;
        IReadOnlyDictionary<Type, bool> GetOpenViewsSnapshot();
        void SetInputBlocked(bool blocked);
    }

    // ===========================
    // 7. AUDIO
    // ===========================
    public enum AudioChannel : byte
    {
        Music = 0,
        Sfx = 1,
        Ui = 2,
        Ambience = 3,
        Voice = 4
    }

    public struct AudioPlayOptions
    {
        public AudioChannel Channel;
        public float Volume;
        public float Pitch;
        public float PitchVariance;
        public bool Loop;
        public float FadeInSeconds;
        public float CooldownSeconds;
        public int MaxPolyphony;
        public Vector3? WorldPosition;
        public Transform FollowTarget;
        public float SpatialBlend;
        public float MinDistance;
        public float MaxDistance;
        public AudioRolloffMode RolloffMode;
        public float DopplerLevel;

        public static AudioPlayOptions DefaultSfx => new()
        {
            Channel = AudioChannel.Sfx,
            Volume = 1f,
            Pitch = 1f,
            PitchVariance = 0f,
            Loop = false,
            FadeInSeconds = 0f,
            CooldownSeconds = 0.04f,
            MaxPolyphony = 4,
            SpatialBlend = 0f,
            MinDistance = 1f,
            MaxDistance = 50f,
            RolloffMode = AudioRolloffMode.Logarithmic,
            DopplerLevel = 0f
        };

        public static AudioPlayOptions Default3D => new()
        {
            Channel = AudioChannel.Sfx,
            Volume = 1f,
            Pitch = 1f,
            PitchVariance = 0.05f,
            Loop = false,
            FadeInSeconds = 0f,
            CooldownSeconds = 0.04f,
            MaxPolyphony = 4,
            SpatialBlend = 1f,
            MinDistance = 2f,
            MaxDistance = 40f,
            RolloffMode = AudioRolloffMode.Logarithmic,
            DopplerLevel = 0f
        };

        public static AudioPlayOptions DefaultUi => new()
        {
            Channel = AudioChannel.Ui,
            Volume = 1f,
            Pitch = 1f,
            Loop = false,
            CooldownSeconds = 0.03f,
            MaxPolyphony = 3,
            SpatialBlend = 0f
        };

        public static AudioPlayOptions DefaultMusic => new()
        {
            Channel = AudioChannel.Music,
            Volume = 1f,
            Pitch = 1f,
            Loop = true,
            FadeInSeconds = 0.6f,
            SpatialBlend = 0f
        };
    }

    /// <summary>Internal voice control contract used by AudioPlaybackHandle (safe against pooled AudioSource reuse).</summary>
    public interface IAudioVoiceController
    {
        bool IsVoiceActive(int voiceId);
        void StopVoice(int voiceId, float fadeOutSeconds = 0f);
        void SetVoiceVolume(int voiceId, float volume);
        void SetVoicePitch(int voiceId, float pitch);
    }

    /// <summary>
    /// Lightweight, pool-safe handle to control an active sound (especially looping 3D/attached SFX).
    /// Calling Stop/SetVolume after the sound finishes or is recycled is a safe no-op.
    /// </summary>
    public readonly struct AudioPlaybackHandle
    {
        private readonly IAudioVoiceController _controller;
        private readonly int _voiceId;

        public AudioPlaybackHandle(IAudioVoiceController controller, int voiceId)
        {
            _controller = controller;
            _voiceId = voiceId;
        }

        public bool IsValid => _controller != null && _voiceId > 0;
        public bool IsPlaying => IsValid && _controller.IsVoiceActive(_voiceId);

        public void Stop(float fadeOutSeconds = 0f)
        {
            if (IsValid) _controller.StopVoice(_voiceId, fadeOutSeconds);
        }

        public void SetVolume(float volume)
        {
            if (IsValid) _controller.SetVoiceVolume(_voiceId, volume);
        }

        public void SetPitch(float pitch)
        {
            if (IsValid) _controller.SetVoicePitch(_voiceId, pitch);
        }

        public static AudioPlaybackHandle None => default;
    }

    public interface IAudioService : IDisposable
    {
        // Fire-and-forget shorthands (no .Forget() boilerplate needed)
        void Play(string clipKey, AudioPlayOptions? options = null);
        void PlayAtPosition(string clipKey, Vector3 position, AudioPlayOptions? options = null);
        void PlayAttached(string clipKey, Transform target, AudioPlayOptions? options = null);
        void PlayMusic(string clipKey, float crossFadeSeconds = 0.6f, float volume = 1f);

        // Direct AudioClip playback (play Inspector-assigned AudioClips without registering a key; returns pool-safe handle)
        AudioPlaybackHandle PlayClip(AudioClip clip, AudioPlayOptions? options = null);
        AudioPlaybackHandle PlayClipAtPosition(AudioClip clip, Vector3 position, AudioPlayOptions? options = null);
        AudioPlaybackHandle PlayClipAttached(AudioClip clip, Transform target, AudioPlayOptions? options = null);
        void PlayMusicClip(AudioClip clip, float crossFadeSeconds = 0.6f, float volume = 1f);

        // Async variants (awaitable when loading via Addressables or sequencing)
        UniTask PlayAsync(string clipKey, AudioPlayOptions? options = null, CancellationToken ct = default);
        UniTask PlayAtPositionAsync(string clipKey, Vector3 position, AudioPlayOptions? options = null, CancellationToken ct = default);
        UniTask<AudioPlaybackHandle> PlayAttachedAsync(string clipKey, Transform target, AudioPlayOptions? options = null, CancellationToken ct = default);
        UniTask PlayMusicAsync(string clipKey, float crossFadeSeconds = 0.6f, float volume = 1f, CancellationToken ct = default);
        UniTask StopChannelAsync(AudioChannel channel, float fadeOutSeconds = 0f, CancellationToken ct = default);

        void PauseChannel(AudioChannel channel, bool paused);
        void PauseAll(bool paused);

        void SetMasterVolume(float volume);
        float GetMasterVolume();
        void SetMasterMuted(bool muted);
        bool IsMasterMuted();

        void SetChannelVolume(AudioChannel channel, float volume);
        float GetChannelVolume(AudioChannel channel);
        void SetChannelMuted(AudioChannel channel, bool muted);
        bool IsChannelMuted(AudioChannel channel);
    }

    // ===========================
    // 8. WEB / CDN / CLOUDFLARE CONTENT
    // ===========================
    public struct WebRequestOptions
    {
        public float TimeoutSeconds;
        public int MaxRetries;
        public bool UseDiskCache;
        public double CacheTtlSeconds;
        public bool AllowStaleCacheOnError;
        public Dictionary<string, string> Headers;

        public static WebRequestOptions Default => new()
        {
            TimeoutSeconds = 15f,
            MaxRetries = 2,
            UseDiskCache = false,
            CacheTtlSeconds = 0,
            AllowStaleCacheOnError = true
        };

        public static WebRequestOptions Cached(double ttlSeconds = 3600) => new()
        {
            TimeoutSeconds = 15f,
            MaxRetries = 2,
            UseDiskCache = true,
            CacheTtlSeconds = ttlSeconds,
            AllowStaleCacheOnError = true
        };
    }

    public interface IWebService : IDisposable
    {
        void SetDefaultHeader(string name, string value);
        void RemoveDefaultHeader(string name);

        UniTask<byte[]> GetBytesAsync(string url, WebRequestOptions? options = null, CancellationToken ct = default);
        UniTask<string> GetTextAsync(string url, WebRequestOptions? options = null, CancellationToken ct = default);
        UniTask<T> GetJsonAsync<T>(string url, WebRequestOptions? options = null, CancellationToken ct = default);
        UniTask<TResponse> PostJsonAsync<TRequest, TResponse>(string url, TRequest payload, WebRequestOptions? options = null, CancellationToken ct = default);

        UniTask<AssetHandle<Texture2D>> LoadTextureAsync(string url, WebRequestOptions? options = null, CancellationToken ct = default);
        UniTask<AssetHandle<Sprite>> LoadSpriteAsync(string url, WebRequestOptions? options = null, CancellationToken ct = default);
        UniTask<Texture2D> LoadTextureAsync(string url, IAssetScope scope, WebRequestOptions? options = null, CancellationToken ct = default);
        UniTask<Sprite> LoadSpriteAsync(string url, IAssetScope scope, WebRequestOptions? options = null, CancellationToken ct = default);

        UniTask<bool> DownloadFileAsync(string url, string destinationPath, IProgress<float> progress = null, WebRequestOptions? options = null, CancellationToken ct = default);
        void ClearDiskCache();
    }
}
