---
name: gamecore-abstractions
description: Overview of GameCore.Abstractions contracts and MasterData (IConfigRepository) separation rules.
---

# GameCore.Abstractions Skill

## Purpose
`GameCore.Abstractions` holds all cross-module interfaces (`IAssetProvider`, `IAssetScope`, `IConfigRepository`, `IPrefabPoolService`, `IStorageService`, `IAutoSaveService`, `ISceneLoader`, `IUIService`, `IUIPresenter`, `IAudioService`) separately from `GameCore.Kernel` so editing an implementation never triggers full-project recompiles.

## MasterData vs SaveData Rule
- **Static Config (Read-Only)**: Implement `IConfigRecord<TId>` and expose via `IConfigRepository<TId, TConfig>`. Never mutate config objects at runtime.
- **Mutable Player State**: Store plain `[Serializable]` POCOs implementing `IVersionedData` via `IStorageService` / `IAutoSaveService`.
- **Runtime State**: Combine Config + Save inside a dedicated pure-C# Service exposing `IReadOnlyReactiveValue<T>` or `EventBus` structs.

## Extending the Framework
To add a custom implementation (e.g. PlayFab Cloud Storage, FMOD Audio, YooAsset):
1. Reference `GameCore.Kernel` and `GameCore.Abstractions`.
2. Implement the target interface (`IStorageBackend`, `IAudioService`, `IAssetProvider`, etc.).
3. Register it in your `AppBootstrapper.ConfigureRoot` via `IModuleInstaller`. Zero changes to existing feature code!
