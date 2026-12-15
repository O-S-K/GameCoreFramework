---
name: demo-survivor-io
description: Reference implementation of a Survivor.io horde roguelite game built on GameCoreFramework demonstrating centralized ITickable horde simulation, RecycleOldest pooling, TimeService pause-on-levelup, Priority Popup Queue, MasterData upgrades, anti-spam SFX, and encrypted+compressed AutoSave.
---

# Demo 2: Survivor.io (Horde Roguelite)

## Quick run (0 prefab setup)
1. Import the `Demo 2 - Survivor.io` sample from Package Manager.
2. Create an empty scene → create an empty GameObject → attach `SurvivorDemoBootstrapper`.
3. Press **Play**:
   - `WASD`: move to dodge enemies and collect the blue XP gems.
   - Weapons automatically aim and fire at the nearest enemy; leveling up pauses the game and opens a popup to pick 1 of 3 upgrade cards.

## Core features put to full use
- **A single `ITickable` for the whole horde**: `SurvivorSimulationSystem` updates hundreds of enemies, bullets and XP gems (0 individual `MonoBehaviour.Update()` calls).
- **`IPrefabPoolService` + `PoolLimitMode.RecycleOldest`**: hard memory caps for Enemies (120), Bullets (150), XP Gems (180) and Hit VFX (60) + `DespawnAfter` stops while gameplay is paused.
- **`ITimeService.SetPaused(true)` + `IUnscaledTickable`**: freezes all enemies/bullets/waves on level-up while UI fades & AutoSave keep running smoothly.
- **Priority Popup Queue (`IUIService.EnqueueAsync`)**: the Level-Up popup (priority `100`) automatically opens before the Boss Wave Warning (priority `50`), and the latter opens as soon as the former closes.
- **Anti-Spam `IAudioService`**: `CooldownSeconds` + `MaxPolyphony` prevent distorted audio when many enemies die at once.
- **Encrypted + Compressed `IStorageService` + `IAutoSaveService`**: saves BestKills / TotalGold / HighestWave to `StorageOptions.Secure("Survivor_Meta", compress: true)`, debounced & auto-flushed.
