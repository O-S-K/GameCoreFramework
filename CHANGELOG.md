# Changelog

All notable changes to this package are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)
and the project uses [Semantic Versioning](https://semver.org/). While the version is `0.x`, minor releases may contain breaking changes.

## [Unreleased]

### Added
- **Module tools in the GameCore Hub** (`GameCore > Dashboard`), each also available as its own dockable window
  (`GameCore > Storage / Audio / Pooling / UI / Events > ... (Window)`). Every tool is a list + detail layout with search,
  sortable columns, right-click menus, a status bar and confirmations on destructive actions.
  - **Setup & Generators**: scene checklist with one-click fixes (GameCoreRoot, UIRoot, EventSystem, bootstrapper, catalogs),
    catalog creation and assignment, generators for a bootstrapper / save data class / service, companion package install.
  - **Storage (Save Data)**: browse every `StorageLocation` and PlayerPrefs, see layers (AES, GZip), read and edit saves with
    Format / 1-Line / Validate / Find, save back with a `.bak`, restore backups, import/export, auto reload on external change.
    Encrypted saves are decoded with a typed passphrase, the scene's key, or the running game's own key in Play Mode.
  - **Audio**: sound manager for every `AudioLibrarySO` — channel sidebar, inline editing of every entry field, Edit Mode preview,
    add selected clips / import folder / drag and drop, mixer binding, problem filter, live mixer and playing voices in Play Mode,
    and a generator for an id constants class (`SoundId.UiClick = "ui_click"`).
  - **Pools**: live monitor (fill bars, peak, memory estimate, history graph, spawn test, +10 prewarm, tuning hints that can be
    applied to the catalog, CSV export) and a catalog editor with inline editing and problem checks.
  - **UI Views**: catalog manager (layers, prefab settings, unassigned references, scan project for views), live Open / Close
    with history, and a Create View flow that writes View + Presenter (+ Model), builds the prefab and adds it to the catalog.
  - **Events**: publish monitor with rates and log, subscriber tree with sticky values, event catalog with "open script",
    a test publisher with an auto-generated form, and a new-event generator.
- **`[GameCoreSettings("Group/Page")]`** on a ScriptableObject puts every asset of that type on a Hub page as a card with its
  inspector embedded (path, Ping, Select, context menu), with a "Create" card for types without an asset and a search that
  also matches field names. Types sharing a path share a page; the first segment picks the sidebar group, otherwise
  game types go to GAME and package types to the new PACKAGES group. Games keep their settings classes; GameCore only
  provides the attribute and the page.
- `IGameCoreDashboardTabProvider` lets packages contribute tabs that need constructor arguments.
- Hub sidebar: pin any page to a PINNED group (banner button or right-click), collapsible groups with counts.
- Debug snapshot APIs for tooling: `EventBus.GetDebugSnapshot`, `PrefabPoolService.GetDebugEntries`,
  `AudioService.GetActiveVoices`, `StorageService.DecodePayload / EncodePayload / HasEncryptionKey`.
- `IGameCoreFillTab`, `GameCoreToolWindow` and `GameCoreEditorUI` so other packages can build tools with the same layout.

### Fixed
- The release-build save-key warning now also covers a passphrase typed into `StorageInstallerBehaviour`
  (`_encryptionPassphrase`); it only checked `GameCoreRoot` before.

### Changed
- `GameCore.Editor` now references the `UniTask` assembly.
- The Hub shortcut is now Ctrl+Alt+G: Ctrl+Shift+G conflicts with Unity 6's "Create Empty Parent".

## [0.9.0] - 2026-12-12

The version was reset from `1.0.0` to `0.9.0`: the API is still settling and has not shipped in a production title yet.

### Added
- MIT license (`LICENSE.md`).
- **Save encryption v3 (`GCA3`)**: keys are now derived with PBKDF2-HMAC-SHA256 and a random salt instead of a single SHA-256 pass.
  Salt and iteration count are stored in the payload, so cloud-exported saves stay portable. `GCA2` and v1 saves are still readable.
- `ISaveKeyProvider`: supply the save passphrase from code (or Keystore/Keychain) instead of serializing it in a scene.
  `StorageModuleInstaller` prefers a registered provider over its constructor passphrase.
- `StorageModuleInstaller(..., kdfIterations)` and `AesEncryptor(passphrase, kdfIterations)`.
- `Core.*` / `Core.Get<T>()` cache resolved singletons per container. `ServiceContainer.Version` exposes the invalidation counter.
- PlayMode test assembly (`Tests/PlayMode`) covering `PrefabPoolService` and async `StorageService`; new EditMode tests for encryption and the `Core` cache.
- GitHub Actions workflow running EditMode + PlayMode with and without Addressables.
- `Docs~/IL2CPP.md` and `Docs~/link.xml.sample`.
- **DI source generator** (`Runtime/Core/SourceGenerators/GameCore.SourceGenerators.dll`, source in `Tools~/SourceGenerators`).
  For every type passed to `Register<T>()`, `Register<TContract, TImpl>()`, `Create<T>()` or `BindPresenter<TView, TPresenter>()` it emits
  a `new T(...)` factory registered in `GeneratedFactories`. `ServiceContainer` uses it instead of `ConstructorInfo.Invoke`, so those
  constructors survive IL2CPP stripping and no reflection runs at boot. Types the generated code cannot name (private nested classes)
  keep using reflection.
- Samples: "Quick Start (10 minutes)" and "Shader - Instanced Lit (URP)" (`GameCore/InstancedLit URP`).
- `SaveKeyBuildCheck`: release builds log a warning for every scene/prefab that stores a save passphrase in a `GameCoreRoot` Inspector field.
- `Tools~/sync-samples.py` keeps `Samples~/Demo_*` identical to the GameCoreDemos project (`--check` for CI).
- Allocation guard tests (`Is.Not.AllocatingGCMemory`) for `EventBus.Publish`, `SwapBackList`, `ServiceContainer.Resolve`, `Core.Get` and `ObjectPool`;
  PlayMode tests for `AudioService`.

### Changed
- **Addressables is now optional.** It was removed from `package.json` dependencies; `GameCore.Modules` enables
  `AddressablesAssetProvider` / `AddressablesSceneLoader` only when `com.unity.addressables` (>= 1.19) is installed
  (`GAMECORE_ADDRESSABLES`). Without it, `useAddressables: true` logs an error and falls back to Resources / Build Settings scenes.
  **Upgrade note:** projects that relied on this package pulling Addressables in must add `com.unity.addressables` to their own manifest.
- Large source files were split without behaviour changes: one type per file for installers/providers, per-module contract files
  (`PoolingContracts.cs`, `StorageContracts.cs`, `SceneContracts.cs`, `UIContracts.cs`, `AudioContracts.cs`, `WebContracts.cs`),
  and partial classes for `UIService`, `PrefabPoolService` and `AudioService`. No public type or namespace changed.
- `ServiceContainer` documentation no longer claims to be reflection-free: auto-wiring (`Register<T>()`, `Create<T>()`) reflects over the
  constructor once per type. The "no public constructor" error now explains IL2CPP stripping and how to fix it.

- `GameCore/InstancedLit` shader moved from `Runtime/Shaders` to the optional sample "Shader - Instanced Lit" (`Samples~/Shader_InstancedLit`).
  It only supports the Built-in Render Pipeline, so it no longer ships in every project. The asset GUID is unchanged.
  **Upgrade note:** if a material uses this shader, import the sample from Package Manager > GameCore Modular Framework > Samples.
- The three demo samples (`Samples~/Demo_SurvivorIO`, `Demo_FPSArena`, `Demo_MatchPuzzle`) were synced with the current GameCoreDemos project;
  they now use the framework performance APIs (`PooledEntityBase`, `SwapBackList`, `GameCore.Kernel.SpatialHashGrid2D`, sub-canvas isolation).
  **Upgrade note:** "Demo 3 - Match-3 Puzzle" now requires Addressables. `com.gamecore.security` is optional: when it is installed the sample
  defines `GAMECORE_SECURITY` and enables the ProtectedInt mirrors and the app-integrity boot check.
- `Tools~/perf-audit.py`: follows helper methods called from Tick/Update (including other files of a partial class), reads expression-bodied
  and single-line bodies, resolves inherited MonoBehaviour bases, counts TextMeshPro/RawImage, skips MAT001 on URP/HDRP, caps the score cost
  per rule, and adds `--include-packages` / `--instancing-on-srp`. Lookups found only in helper methods are reported as WARN.

### Fixed
- `ObjectPool<T>.Rent()` allocated a `LinkedListNode` on every call (so did every `PrefabPoolService` spawn). Nodes are now reused.
- `.gitignore` ignored every folder named `Build/`, which silently excluded `Editor/Build` from the repository.
  Unity project folders are now anchored to the repo root.
- **The framework did not compile from a clean install**: `Editor/Build` had never been committed (see above), so
  `BuildDashboardTab` and `StudioProductionSystemsTests` referenced missing types. The build pipeline was rewritten:
  `GameCoreBuildProfileSO` (same script GUID and fields, so existing Dev/Staging/Prod profile assets keep working),
  `BuildEnvironmentKind`, `BuildValidationReport` (Pass/Warning/Error items with stable codes), `GameCoreBuildRunner`
  (`CreateDefaultProfiles`, `ValidateProfile`, `ResolveOutputPath`, `Build`, `FindProfile`, `EffectiveDefines`) and
  `GameCoreBuildCLI.BuildFromCommandLine` (`-profile`, `-output`, `-validateOnly`; exit codes 0/1/2/3).
  Validation covers: build support installed, scenes, forbidden defines (a define in DefinesToAdd wins over DefinesToRemove),
  development flags on Prod, IL2CPP / ARM64 / app bundle for stores, custom keystore on Prod, version, output path, and
  GameCore Security's pre-build audit through reflection when installed. Player settings changed for a build are restored
  afterwards (the bumped version code is kept).
- `Tools~/perf-audit.py` reported `PASS | Score=100` without scanning anything when the project lived under a folder named
  `Temp`, `Builds`, `Logs`, `Library`, `Obj` or `External`. An empty scan now prints `EMPTY` and `--check` exits with 2.
- Skill router hook: the unaccented keyword `cham` also matched "chạm"/"chấm" and the file pattern `Pool` matched every pooling file.

### Known issues
- Saves written by 0.9.0 cannot be read by earlier versions of the framework.
