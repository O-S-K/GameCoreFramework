# Changelog

All notable changes to this package are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)
and the project uses [Semantic Versioning](https://semver.org/). While the version is `0.x`, minor releases may contain breaking changes.

## [Unreleased]

### Added
- **UI focus for keyboard and gamepad** (`IUIFocusService`, driven by `com.gamecore.input`; off until something sets `FocusMode`, so
  existing games are unchanged). The top popup or screen takes the EventSystem selection, keeps navigation inside it, and gives it
  back to the button that opened it. Lists scroll to the focused item. `UIViewBase` has an optional **Default Focus**.
- `VirtualScrollView` keeps the focus on the same item index when `SetData` rebuilds the list.
- Fixed: a `UIService` started in the same frame another was disposed adopted the old UI root, and lost its views a frame later.
- **Audio Editor** (`GameCore > Audio > Audio Editor`, also a Hub page and "Edit clips…" in the Sound Manager). Waveform with
  draggable trims and fades, zoom, click to play from a point, level meter; per-clip volume, pan, pitch, delay, effects and
  automation lanes; copy / paste of settings; full Undo. Settings are stored in the `AudioLibrarySO`, audio files are not touched.
  "Save as .wav" renders a clip with its settings (plus normalize, reverse, mono) to a new file.
- `AudioClipEntry.ClipEdits` (`AudioClipEdit`): trim, fades, delay, volume, pan, pitch, automation and effects per clip, applied by
  `AudioService` and by the editor preview. Clips without settings play exactly as before.
- `AudioClipEntry.ClipPlayMode`: random without repeat (default, as before), random by weight, shuffle, sequence, first only.
- `LoopCrossfadeSeconds` on entries and `AudioPlayOptions`: loops overlap their end with their start. `PlayMusic` uses it too.
- `VolumeVariance` on entries and `AudioPlayOptions`.
- **Handles from `Play` by id**: `Play`, `PlayAtPosition` and `PlayAttached` return an `AudioPlaybackHandle` (valid when the clip is
  in the library; sounds loaded through Addressables return `None`, use `PlayAttachedAsync`). New on the handle: `SetPan`, `Pause`,
  `Resume`, `Seek`, `Time`.
- `PlayClip` / `PlayClipAtPosition` / `PlayClipAttached` take an optional `AudioClipEdit` (trim, fades, pan, effects...).
- Clip settings for sounds loaded by Addressables key (`AudioClipEdit.AddressablesKey`, edited in the Audio Editor on a preview clip).
- **Ducking**: `DuckChannels`, `DuckVolume`, `DuckFadeSeconds` on entries and `AudioPlayOptions` turn other channels down while a
  sound plays. `AudioService.GetChannelDuck(channel)`.
- **Intro / outro**: `IntroClip` plays once before the clip (sample-accurate handover), `OutroClip` plays when the sound is stopped.
- **Boost**: `AudioClipEdit.BoostDb` (up to +12 dB) makes a clip louder than volume 1, through `AudioGainFilter` (not on WebGL).
- **Crowds of sounds** (machine guns, many soldiers):
  - `VoiceSteal` on entries and `AudioPlayOptions`: when `MaxPolyphony` is reached, drop the new sound (default, as before), stop
    the oldest, or stop the farthest (a new sound farther than all others is dropped). Stolen sounds fade out in 30 ms.
  - Voice limit per channel: `AudioLibrarySO.VoiceLimits` (Sound Manager > Mixer) or `AudioService.SetChannelVoiceLimit`.
  - `AudioPlayOptions.Emitter`: the cooldown counts per emitter, so soldiers firing the same id keep their own rhythm.
  - `AudioSource.priority` follows the distance to the listener (music and voice lines first), so Unity silences far sounds
    first when it runs out of real voices. `AudioService.SetListener` overrides the listener that is found automatically.
- `AudioLibrarySO.InvalidateLookups()`: call it after changing `Entries` from code. The Sound Manager no longer uses reflection for it.

### Changed (breaking for custom implementations)
- `IAudioService.Play*` by id return `AudioPlaybackHandle` instead of `void`, `PlayClip*` take an extra optional parameter, and
  `IAudioVoiceController` has `SetVoicePan`, `PauseVoice`, `SeekVoice`, `GetVoiceTime`. Calling code compiles unchanged; classes that
  implement these interfaces must add the members.

### Changed
- `PostJsonAsync` is sent once by default. It used to retry twice, which could claim or pay twice when only the response was lost.
  Ask for retries with `WebRequestOptions.MaxRetries` on endpoints that are safe to call twice.
- `DownloadFileAsync`: `TimeoutSeconds` is the longest wait without receiving data, no longer the time for the whole file.
- `DownloadDependenciesAsync` throws when the download fails or the key does not exist, instead of reporting 100%.
  `GetDownloadSizeAsync` throws when the size cannot be read; an unknown key is still 0.
- `Tick.Every` passes the time since the previous call without the remainder it reports next time (it was counted twice).
- `AsyncStateMachine`: transitions queued during a failed or cancelled transition run before the error reaches the caller.
- `Encrypt = true` without a save key logs an error. `migratePlaintextSaves` (off by default) reads the unencrypted saves of a
  game that gets its key in an update.

### Fixed
- Saves: a slow `SaveAsync` could overwrite a later `Save` (autosave in flight while the app pauses) or bring back a deleted save.
- Autosave lost changes when a save failed or the app was killed while one was in flight, and one failing data provider stopped
  the flush of all others.
- An empty save file was read as "no save" without trying the `.bak`.
- Pools at their limit kept the slot of instances that were destroyed instead of despawned, until `Spawn` returned null. Pools
  without a limit kept them in memory, and all pools counted them as active.
- Scenes: cancelling a load that waits for its minimum time blocked every later load; a multi-scene load with a minimum time
  or an activation gate never finished.
- `GoBackAsync` showed an empty screen when the previous one uses `DestroyAndRelease`; it is loaded again.
- `EventBus` could skip or repeat handlers when a handler (un)subscribed and the same event was published again, or while
  `PublishAsync` waited.
- Queued popups open after a scene change closed the popup before them.
- A looping clip with a trimmed start could play from 0 s for a frame (longer in an unfocused editor). Trimmed clips now stop on
  the audio clock and only untrimmed clips use the native loop.
- Trimmed loops without crossfade hand over to the next pass on the audio clock (no gap of a frame between passes).
- An echo / reverb tail could be cut by the end scheduled for the clip.
- Resuming (or `PauseAll(false)` on) a sound that was never paused moved the start of the loop after an intro.
- `PlayMusic` of the music that was playing its outro did nothing.
- Plays refused by cooldown or polyphony advanced Sequence / Shuffle.
- `StealFarthest` on 2D sounds (all at distance 0) behaved like `RejectNew`; now the oldest gives way. Sounds that only ring
  out an effect tail give way first in every mode.
- The cooldown table no longer grows forever with many emitters; `AudioListener.pause` holds scheduled starts and ends.
- Voice limits edited in the library during Play Mode take effect.
- A paused sound no longer expires while it is paused.
- Changing a channel volume or mute during a fade is no longer overwritten by the fade.
- A fade out could stop an unrelated sound that had meanwhile reused the same pooled voice (`StopVoice` and `StopChannelAsync`).
- A cancelled fade (`StopChannelAsync(..., ct)`, `PlayMusicAsync(..., ct)`) left its voices playing forever.

## [0.9.0] - 2026-12-15

The version was reset from `1.0.0` to `0.9.0`: the API is still settling and has not shipped in a production title yet.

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
- `GameCore.Editor` now references the `UniTask` assembly.
- The Hub shortcut is now Ctrl+Alt+G: Ctrl+Shift+G conflicts with Unity 6's "Create Empty Parent".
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
- The release-build save-key warning now also covers a passphrase typed into `StorageInstallerBehaviour`
  (`_encryptionPassphrase`); it only checked `GameCoreRoot` before.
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
