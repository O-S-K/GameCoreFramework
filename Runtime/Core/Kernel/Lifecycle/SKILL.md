---
name: gamecore-update-manager
description: Use when scheduling per-frame or throttled updates via ITickService (Core.Tick), ManagedBehaviour, or multi-threaded C# Job System managers (DataJobUpdateManager, TransformJobUpdateManager, JobTransformBehaviour).
---

# GameCore Managed & Job Update Manager

Inspired by `gilzoide/unity-update-manager` and integrated directly into `com.gamecore.framework` (`Core.Tick`).

## Two Tiers of Update Management

### 1. Normal Tier — Managed Update (0 Unity `Update()` interop overhead)
- **Pure C# Services / Presenters / FSM States**:
  - Implement `ITickable`, `IUnscaledTickable`, `IFixedTickable`, or `ILateTickable` (plus optional `IPrioritized` & `ITickGrouped`).
  - Or subscribe inline with `IDisposable` into `SubscriptionBag`:
    ```csharp
    Subscriptions.Add(Core.Tick.SubscribeUpdate(dt => RefreshRadar(dt), TickGroup.Gameplay));
    Subscriptions.Add(Core.Tick.Every(0.2f, _ => ScanNearbyEnemies(), group: TickGroup.Enemy));
    Subscriptions.Add(Core.Tick.EveryFrames(3, _ => UpdateMinimap()));
    ```
- **Pooled / Dynamic `MonoBehaviour`s (`ManagedBehaviour`)**:
  - Inherit `ManagedBehaviour` + implement `ITickable` (do **NOT** write Unity `void Update()`!).
  - Auto-registers in `OnEnable()` and auto-unregisters in `OnDisable()` (100% Pool-safe, works with or without `AppBootstrapper` via `PlayerLoop` fallback).
- **Per-Channel Bullet-Time & Cutscene Pause (`TickGroup`)**:
  ```csharp
  Core.Tick.SetGroupTimeScale(TickGroup.Enemy, 0.2f); // Slow-mo enemies while Player stays 1.0x
  Core.Tick.SetGroupPaused(TickGroup.Gameplay, true); // Pause gameplay while Camera/VFX continue
  ```

### 2. Job Tier — Multi-Threaded C# Job System (500–10,000+ objects across CPU cores)
- **`TransformJobUpdateManager<TData, TJob>`** (`IJobParallelForTransform` + `TransformAccessArray`) & **`JobTransformBehaviour<TData, TJob>`**:
  - Schedules on worker threads in `Tick()` (`Update`) and completes in `LateTick()` (`LateUpdate`) for full Main-Thread overlap.
  - O(1) swap-back registration/removal; respects `TickGroup` Pause & `TimeScale`; leak-free disposal via `JobUpdateRegistry`.
  - Built-in ready components: `JobLinearMover` (bullets/debris) and `JobBobAndSpinner` (coins/XP gems).
- **`DataJobUpdateManager<TData, TJob>`** (`IJobParallelFor` + `NativeArray<TData>`):
  - Pure unmanaged struct simulation across all worker threads with stable O(1) `JobEntryHandle`s.
  - Always use blittable fields inside `TData` (`byte` instead of `bool`).
