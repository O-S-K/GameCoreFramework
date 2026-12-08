---
name: demo-fps-arena
description: Reference implementation of a competitive FPS Arena game built on GameCoreFramework demonstrating Round FSM, RecycleOldest Pooling, 3D Spatial Audio, MVP HUD, MasterData weapons, and AutoSave career stats.
---

# Demo 1: FPS Arena (Bắn súng FPS đối kháng)

## Cách chạy nhanh (0 setup prefab)
1. Import sample `Demo 1 - FPS Arena` từ Package Manager.
2. Tạo 1 Scene trống → Tạo GameObject trống → Gắn component `FpsArenaDemoBootstrapper`.
3. Bấm **Play**:
   - `WASD`: di chuyển | **Giữ chuột phải** (hoặc `ESC` khóa chuột): xoay góc nhìn | **Chuột trái**: bắn
   - `1 / 2 / 3`: đổi vũ khí từ `WeaponConfigRepository` (Rifle / SMG / Sniper) | `R`: thay đạn

## Core Features được khai thác tối đa
- **`AsyncStateMachine`**: `FpsWarmupState` → `FpsCombatRoundState` → `FpsRoundEndState` tự động chuyển vòng.
- **`ITimeService` Slow-Mo**: Kích hoạt killcam `SetTimeScale(0.25f)` khi ghi điểm quyết định và tự khôi phục bằng `ScheduleAfter(..., useUnscaledTime: true)`.
- **`IPrefabPoolService`**: `PoolLimitMode.RecycleOldest` cho tia đạn (`FPS_Projectiles`) và impact VFX (`FPS_VFX`), `DespawnAfter` chạy đồng bộ theo `ITimeService`, tự đăng ký `SceneBoundGroup`.
- **`ITickable` thuần C#**: `FpsCombatSystem` quản lý toàn bộ đạn và AI Bot trong 1 vòng lặp tập trung (0 `Update()` trên từng đạn/bot).
- **`IAudioService` 3D Spatial**: `PlayAtPositionAsync` kèm `PitchVariance` và `Cooldown`/`MaxPolyphony`.
- **MVP UI + `ReactiveValue`/`ReactiveList`**: `FpsHudView` + `FpsHudPresenter` tự đồng bộ HP, Ammo, Score, Killfeed qua `SubscriptionBag`.
- **`IStorageService` + `IAutoSaveService`**: Lưu Career Stats có mã hóa AES (`StorageOptions.Secure("FPS_Career")`) theo cơ chế debounce & auto-flush.
