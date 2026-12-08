---
name: demo-survivor-io
description: Reference implementation of a Survivor.io horde roguelite game built on GameCoreFramework demonstrating centralized ITickable horde simulation, RecycleOldest pooling, TimeService pause-on-levelup, Priority Popup Queue, MasterData upgrades, anti-spam SFX, and encrypted+compressed AutoSave.
---

# Demo 2: Survivor.io (Horde Roguelite)

## Cách chạy nhanh (0 setup prefab)
1. Import sample `Demo 2 - Survivor.io` từ Package Manager.
2. Tạo Scene trống → Tạo GameObject trống → Gắn `SurvivorDemoBootstrapper`.
3. Bấm **Play**:
   - `WASD`: di chuyển tránh quái và hút ngọc XP xanh.
   - Vũ khí tự động ngắm bắn kẻ địch gần nhất; lên cấp tự động Pause và mở Popup chọn 1 trong 3 thẻ nâng cấp.

## Core Features được khai thác tối đa
- **1 `ITickable` duy nhất cho toàn bộ Horde**: `SurvivorSimulationSystem` cập nhật hàng trăm quái, đạn, ngọc XP (0 `MonoBehaviour.Update()` lẻ).
- **`IPrefabPoolService` + `PoolLimitMode.RecycleOldest`**: Chặn trần bộ nhớ cứng cho Enemies (120), Bullets (150), XP Gems (180), Hit VFX (60) + `DespawnAfter` dừng theo pause gameplay.
- **`ITimeService.SetPaused(true)` + `IUnscaledTickable`**: Đóng băng toàn bộ quái/đạn/wave khi lên cấp trong khi UI Fade & AutoSave vẫn chạy mượt.
- **Priority Popup Queue (`IUIService.EnqueueAsync`)**: Popup Level-Up (priority `100`) tự động ưu tiên mở trước Boss Wave Warning (priority `50`), cái sau tự mở ngay khi đóng cái trước.
- **Anti-Spam `IAudioService`**: `CooldownSeconds` + `MaxPolyphony` chống rè loa khi tiêu diệt hàng loạt quái.
- **Encrypted + Compressed `IStorageService` + `IAutoSaveService`**: Lưu BestKills / TotalGold / HighestWave vào `StorageOptions.Secure("Survivor_Meta", compress: true)` có debounce & auto-flush.
