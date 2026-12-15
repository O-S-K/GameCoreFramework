---
name: demo-fps-arena
description: Reference implementation of a competitive FPS Arena game built on GameCoreFramework demonstrating Round FSM, RecycleOldest Pooling, 3D Spatial Audio, MVP HUD, MasterData weapons, and AutoSave career stats.
---

# Demo 1: FPS Arena (Competitive FPS Shooter)

## Quick run (0 prefab setup)
1. Import the `Demo 1 - FPS Arena` sample from Package Manager.
2. Create an empty scene → create an empty GameObject → attach the `FpsArenaDemoBootstrapper` component.
3. Press **Play**:
   - `WASD`: move | **Hold right mouse button** (or `ESC` to lock the cursor): look around | **Left mouse button**: shoot
   - `1 / 2 / 3`: switch weapons from `WeaponConfigRepository` (Rifle / SMG / Sniper) | `R`: reload

## Core features put to full use
- **`AsyncStateMachine`**: `FpsWarmupState` → `FpsCombatRoundState` → `FpsRoundEndState` advance rounds automatically.
- **`ITimeService` slow-mo**: triggers a killcam with `SetTimeScale(0.25f)` on the deciding kill and restores itself with `ScheduleAfter(..., useUnscaledTime: true)`.
- **`IPrefabPoolService`**: `PoolLimitMode.RecycleOldest` for projectiles (`FPS_Projectiles`) and impact VFX (`FPS_VFX`), `DespawnAfter` runs in sync with `ITimeService`, and `SceneBoundGroup` is registered automatically.
- **Pure C# `ITickable`**: `FpsCombatSystem` manages all projectiles and AI bots in one centralized loop (0 `Update()` calls per projectile/bot).
- **`IAudioService` 3D Spatial**: `PlayAtPositionAsync` with `PitchVariance` and `Cooldown`/`MaxPolyphony`.
- **MVP UI + `ReactiveValue`/`ReactiveList`**: `FpsHudView` + `FpsHudPresenter` keep HP, Ammo, Score and Killfeed in sync through a `SubscriptionBag`.
- **`IStorageService` + `IAutoSaveService`**: saves Career Stats with AES encryption (`StorageOptions.Secure("FPS_Career")`), debounced and auto-flushed.
