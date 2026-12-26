using GameCore.Abstractions;
using GameCore.Assets;
using GameCore.Audio;
using GameCore.Data;
using GameCore.Kernel;
using GameCore.Performance;
using GameCore.Pooling;
using GameCore.Scene;
using GameCore.Storage;
using GameCore.UI;
using GameCore.Web;
using UnityEngine;

namespace GameCore
{
    /// <summary>
    /// All-in-one Scene-visible module configurator!
    /// Replaces 6 separate child Installer objects with a single clean Inspector panel where you toggle and configure
    /// Assets, Storage, Audio, Pooling, Scene, and UI (bound to a Scene UIRoot with 0/1 + iPad scaling).
    /// </summary>
    public sealed class GameCoreRoot : MonoModuleInstaller
    {
        [Header("1. Assets")]
        [SerializeField] private bool _enableAssets = true;
        [SerializeField] private bool _useAddressables = false;

        [Header("2. Storage (Save / Load)")]
        [SerializeField] private bool _enableStorage = true;
        [SerializeField] private StorageFormat _saveFormat = StorageFormat.Json;
        [SerializeField] private StorageLocation _saveLocation = StorageLocation.PersistentData;
        [SerializeField] private string _saveSubFolder = "Saves";
        [SerializeField] private bool _encryptSaves = false;
        [SerializeField] private bool _compressSaves = true;
        [SerializeField] private bool _keepBackup = true;
        [Tooltip("Convenience for prototypes only: this passphrase is stored in plain text inside the scene file. " +
                 "For shipped builds leave it empty and register an ISaveKeyProvider (or set GameCoreRoot.RuntimeSaveKeyProvider).")]
        [SerializeField] private string _encryptionKey = "";
        [Tooltip("Turn on when an update adds a save key to a game that shipped without one: old unencrypted saves are still read, and encrypted on the next save. " +
                 "While on, players can replace an encrypted save with an edited plain one.")]
        [SerializeField] private bool _migratePlaintextSaves = false;

        [Header("3. Audio")]
        [SerializeField] private bool _enableAudio = true;
        [SerializeField] private AudioLibrarySO _audioLibrary;
        [SerializeField, Min(4)] private int _audioPoolSize = 16;

        [Header("4. Pooling")]
        [SerializeField] private bool _enablePooling = true;
        [SerializeField] private PoolCatalogSO _poolCatalog;

        [Header("5. Scene Loader")]
        [SerializeField] private bool _enableScene = true;
        [SerializeField] private bool _useAddressablesScenes = false;

        [Header("6. UI (Multi-Canvas 0/1 + iPad)")]
        [SerializeField] private bool _enableUI = true;
        [SerializeField] private UIRoot _sceneUIRoot;
        [SerializeField] private UICatalogSO _uiCatalog;
        [SerializeField] private bool _useFadeTransition = true;
        [SerializeField, Min(0.01f)] private float _fadeDuration = 0.14f;

        [Header("7. Web / CDN (Cloudflare R2, JSON, Banners)")]
        [SerializeField] private bool _enableWeb = true;
        [SerializeField] private string _webCacheSubFolder = "GameCoreWebCache";

        [Header("8. Performance & Device Tiers")]
        [SerializeField] private bool _enablePerformance = true;
        [SerializeField] private PerformanceProfileSO _performanceProfile;

        [Header("9. Data Tables (Baked CSV / Google Sheets)")]
        [SerializeField] private bool _enableDataTables = true;
        [SerializeField] private DataCatalogSO _dataCatalog;

        public UIRoot SceneUIRoot => _sceneUIRoot;
        public UICatalogSO UICatalog => _uiCatalog;
        public AudioLibrarySO AudioLibrary => _audioLibrary;
        public PoolCatalogSO PoolCatalog => _poolCatalog;

        public void ConfigureAll(
            UIRoot sceneUIRoot,
            UICatalogSO uiCatalog,
            AudioLibrarySO audioLibrary,
            PoolCatalogSO poolCatalog,
            string encryptionKey = "",
            string saveSubFolder = "Saves",
            bool useFadeTransition = true,
            bool useAddressables = false)
        {
            _useAddressables = useAddressables;
            _encryptionKey = encryptionKey ?? "";
            _encryptSaves = !string.IsNullOrEmpty(_encryptionKey);
            _saveSubFolder = string.IsNullOrEmpty(saveSubFolder) ? "Saves" : saveSubFolder;
            _audioLibrary = audioLibrary;
            _poolCatalog = poolCatalog;
            _sceneUIRoot = sceneUIRoot;
            _uiCatalog = uiCatalog;
            _useFadeTransition = useFadeTransition;
        }

        /// <summary>
        /// Optional runtime save-key provider (e.g. wired by GameCore.Security compiled XOR vault at BeforeSceneLoad)
        /// so production Scenes never store plaintext encryption passphrases in level0!
        /// </summary>
        public static System.Func<string> RuntimeSaveKeyProvider;

        /// <summary>
        /// Optional runtime UI transition decorator (e.g. wired by com.gamecore.uianimation at BeforeSceneLoad)
        /// that wraps the configured fallback transition so views with UIAnimator automatically play Show/Hide timelines.
        /// </summary>
        public static System.Func<IUITransition, IUITransition> RuntimeUITransitionDecorator;

        public static IUITransition ResolveTransition(IUITransition fallback)
        {
            return RuntimeUITransitionDecorator != null ? RuntimeUITransitionDecorator(fallback) : fallback;
        }

        public override void Install(ServiceContainer container)
        {
            if (_enableAssets)
                container.Install(new AssetsModuleInstaller(_useAddressables));

            if (_enableStorage)
            {
                var opt = new StorageOptions
                {
                    Format = _saveFormat,
                    Location = _saveLocation,
                    SubFolder = _saveSubFolder,
                    Encrypt = _encryptSaves,
                    Compress = _compressSaves,
                    KeepBackup = _keepBackup
                };
                string resolvedKey = !string.IsNullOrEmpty(_encryptionKey)
                    ? _encryptionKey
                    : (RuntimeSaveKeyProvider != null ? RuntimeSaveKeyProvider() : string.Empty);
                container.Install(new StorageModuleInstaller(resolvedKey, opt, migratePlaintextSaves: _migratePlaintextSaves));
            }

            if (_enablePooling)
                container.Install(new PoolingModuleInstaller(_poolCatalog));

            if (_enableScene)
                container.Install(new SceneModuleInstaller(_useAddressablesScenes));

            if (_enableUI)
            {
                IUITransition fallback = _useFadeTransition
                    ? new CanvasGroupFadeTransition(_fadeDuration)
                    : new InstantUITransition();
                IUITransition transition = ResolveTransition(fallback);

                UIRootConfig cfg = _sceneUIRoot != null ? _sceneUIRoot.Config : UIRootConfig.PortraitOverlay;
                container.Install(new UIModuleInstaller(_uiCatalog, cfg, transition, _sceneUIRoot));
            }

            if (_enableAudio)
                container.Install(new AudioModuleInstaller(_audioLibrary, _audioPoolSize));

            if (_enableWeb)
                container.Install(new WebModuleInstaller(_webCacheSubFolder));

            if (_enablePerformance)
                container.Install(new PerformanceModuleInstaller(_performanceProfile));

            if (_enableDataTables)
                container.Install(new DataModuleInstaller(_dataCatalog));
        }
    }
}
