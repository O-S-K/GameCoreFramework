---
name: gamecore-assets
description: How to load, cache, preload, download remote dependencies, and auto-release assets via IAssetProvider and IAssetScope (Addressables + Resources).
---

# GameCore.Assets Skill

## Setup
```csharp
container.Install(new AssetsModuleInstaller(useAddressables: true)); // false = Resources fallback
// Addressables is optional: without com.unity.addressables installed, useAddressables: true logs an error and falls back to Resources.
```

## Key Features
- **Single-Flight Deduplication**: Concurrent `LoadAsync<T>("same_key")` calls share a single Addressables operation.
- **Ref-Counted Cache**: Handle is released to Addressables only when every caller disposes its `AssetHandle<T>`.
- **Automatic Cleanup (`IAssetScope`)**: Resolve `IAssetScope` per SceneScope or use `Assets` inside `UIPresenterBase` — disposing the scope releases every loaded asset & instantiated GameObject automatically.

## Common Usage
```csharp
// 1. Scoped load (RECOMMENDED — zero leak risk, auto-releases on Dispose)
using var scope = Core.Assets.CreateScope();
var sprite = await scope.LoadAsync<Sprite>("icon_sword", ct);
var boss = await scope.InstantiateAsync<Enemy>("boss_prefab", spawnPos, Quaternion.identity, ct: ct);

// 2. Sync cache lookup / sync load (for Resources or preloaded assets)
if (Core.Assets.TryGetCached<Sprite>("icon_sword", out var cachedSprite)) { /* 0 async overhead */ }
using var syncHandle = Core.Assets.LoadSync<TextAsset>("config_weapons");

// 3. Hot-update Catalog (Cloudflare R2 / CDN) + Safe existence check + DLC download size prompt
await Core.Assets.UpdateCatalogsAsync(ct);
if (await Core.Assets.ExistsAsync("dlc_chapter2", ct))
{
    long bytes = await Core.Assets.GetDownloadSizeAsync("dlc_chapter2", ct);
    if (bytes > 0)
        await Core.Assets.DownloadDependenciesAsync("dlc_chapter2", progress, ct); // throws when the download fails: catch it and offer a retry
}
await Core.Assets.PreloadAsync<AudioClip>(new[] { "sfx_a", "sfx_b" }, ct);
Core.Assets.ReleasePreloaded(); // Free memory when leaving a level / chapter!
```

## Pitfalls to Avoid
- NEVER leak `AssetHandle<T>` returned by `IAssetProvider.LoadAsync`; prefer `IAssetScope` in Scenes and Presenters.
- Always pass a valid `CancellationToken` (e.g. `ViewToken` or `SceneCancellationToken`).
