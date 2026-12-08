---
name: gamecore-pooling
description: How to use ObjectPool<T> and IPrefabPoolService for zero-GC spawning, RecycleOldest capping, Spread Prewarm, component caching, and scene-bound groups.
---

# GameCore.Pooling Skill

## Setup
```csharp
container.Install(new PoolingModuleInstaller(poolCatalogSO));
```

## Capabilities
- **Sync Prefab Shorthands (0 async overhead)**: `Core.Pool.Spawn(prefab)`, `Spawn(prefab, pos)`, `Spawn(prefab, parent)`, `Spawn<Bullet>(bulletPrefab, pos)`.
- **Sync Key Spawn (from `PoolCatalogSO` or `RegisterKey`)**: Any prefab entry in `PoolCatalogSO` is auto-keyed (`AssetKey` or `Prefab.name`), allowing zero-GC `Core.Pool.Spawn("bullet_rifle", pos)` / `Spawn<Bullet>("bullet_rifle", pos)`!
- **Async Addressables Spawn**: `await Core.Pool.SpawnAsync<Enemy>("enemy_goblin", pos, rot, group: "Enemies", ct: ct)`.
- **Re-entrant Safe Cached `IPoolable[]`**: `IPoolable` components are cached once per instance on creation — zero `GetComponentsInChildren` on Spawn/Despawn and safe if `OnDespawned()` spawns another pooled VFX!
- **Automatic `TrailRenderer` & `ParticleSystem` Reset**: Automatically clears trails (`TrailRenderer.Clear()`) and stops/clears particles on Despawn/Recycle so reused projectiles never draw screen-spanning trails.
- **Organized Group Hierarchy & Stats**: Pooled objects are grouped under `[GameCore.PoolRoot]/[Group] <Name>`. Inspect counts anytime via `Core.Pool.TryGetStats(keyOrPrefab, out var stats)` or check `Core.Pool.IsSpawned(go)`.
- **Spread Prewarm & Cleanup**: `await PrewarmAsync("vfx_hit", 40, itemsPerFrame: 4)`, `DespawnAfter(goOrComp, 1.2f)`, `DespawnGroup("Bullets")`, `DespawnAll()`, `ClearGroup("BattleVFX")`, `RegisterSceneBoundGroup("BattleVFX")`.

## Best Practices
- Always set `maxSize` + `PoolLimitMode.RecycleOldest` for high-frequency VFX, bullets, and floating damage texts.
- Group pools by lifecycle (`"Persistent"`, `"Battle"`, `"UI_FX"`) so you can call `DespawnGroup` or `ClearGroup` cleanly.
