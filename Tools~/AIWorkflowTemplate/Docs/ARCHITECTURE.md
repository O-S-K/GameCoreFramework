# GameCore Architecture Reference

## 1. Layered Package Architecture (Downward-Only)
Dependencies MUST only point downward. Verified automatically by `tools/depgraph.py --check` and `GameCore -> Dashboard (Hub) -> Architecture Guard`.

| Layer | Assemblies | Responsibility | Allowed Dependencies |
|---|---|---|---|
| **L0 Kernel** | `GameCore.Core`, `GameCore.Core.Burst` | ServiceContainer, `Core` facade, EventBus, 2-tier `TickRunner` & C# Job Update Managers, `AsyncBootPipeline` (timeout/fail-soft), Reactive, FSM | `UniTask` (+ optional `Unity.Burst`) |
| **L1 Modules** | `GameCore.Modules` | UI (MVP + Layers + VirtualScrollView), Audio (0-GC pooled), Pooling (generation handles), Assets (Addressables/Resources), Scene, Storage (atomic + encrypted), Web, **Performance & Device Tiers**, **DataTableSO Baker/Query** | `L0` + Unity built-in modules |
| **L2 Domain Packages** | `GameCore.Security`, `GameCore.Debug`, `GameCore.UIAnimation` | Independent vertical systems. **MUST NOT reference each other.** | `L0`, `L1` |
| **L3 Editor** | `GameCore.Editor`, `GameCore.*.Editor` | Unified Studio Hub (`IGameCoreDashboardTab`), Build Profiles & CLI, Data Baker, Architecture Guard, Security Wizard, Debug Filter, Timeline Studio | Own Runtime + `GameCore.Editor` |
| **L4 Game** | `Game.*` / `GameCore.Demo.*` | Game features, gameplay systems, UI screens, data tables, custom Dashboard tabs | `L0`, `L1`, `L2` |

## 2. Core Service Facades (`GameCore.Core`)
Always depend on interfaces (`GameCore.Abstractions`), resolved via constructor injection or `Core.*`:
- `Core.UI` (`IUIService`) — Layer-managed MVP views, popup priority queue, `HideAndCache` safe.
- `Core.Audio` (`IAudioService`) — Channel volumes, pooled 0-GC voices, music crossfade & ducking.
- `Core.Pool` (`IPrefabPoolService`) — Zero-static generation-checked prefab pools (`RecycleOldest` / expand).
- `Core.Storage` (`IStorageService`) & `Core.AutoSave` (`IAutoSaveService`) — Versioned atomic saves + migrators.
- `Core.Scene` (`ISceneLoader`) & `Core.Assets` (`IAssetProvider`) — Async ref-counted loading.
- `Core.Events` (`IEventBus`) — Zero-GC struct events with dirty-flag snapshot caching.
- `Core.Tick` (`ITickService`) — Grouped update loops (`TickGroup.Default`, `Gameplay`, `Player`, `Enemy`, `Camera`, `Vfx`, `UI`) with per-group Pause & TimeScale.
- `Core.Performance` (`IPerformanceService`) — Hardware tier classification (`Low/Mid/High/Ultra`), RenderScale, Adaptive Thermal/FPS Guard.
- `Core.Data` (`IDataTableService`) — O(1) typed `DataTableSO<TKey, TRow>` queries with A/B variant overrides.
- `Core.Log` (`ILogService`) & `Core.Time` (`ITimeService`) & `Core.Web` (`IWebService`).

## 3. Boot Sequence (`AsyncBootPipeline`)
Use `AsyncBootPipeline` for deterministic cold-start loading:
1. Critical core steps (Save load, Data catalog) run with `isOptional: false`.
2. External/network steps (your project's SDK init, remote config, CDN) run inside `ParallelBootStep` with explicit `timeoutSeconds` and `isOptional: true` so offline/slow networks NEVER soft-lock the Splash screen.
3. Inspect `pipeline.LastReport.ToSummaryString()` for cold-start profiling.

## 4. Two-Tier Update System
- **Tier 1 (Normal Managed):** `ITickable` / `IFixedTickable` / `ILateTickable` / `IUnscaledTickable` or `ManagedBehaviour` (auto-registers on `OnEnable`, unregisters on `OnDisable`, 100% Pool-safe).
- **Tier 2 (High-Volume Multi-Threaded Jobs):** `JobTransformBehaviour<TData, TJob>` (`IJobParallelForTransform` + `TransformAccessArray`) or `DataJobUpdateManager<TData, TJob>` (`IJobParallelFor` + `NativeArray<TData>`) for hundreds/thousands of projectiles, gems, enemies, or props. Optional Burst acceleration via `GameCore.Core.Burst`.

## 5. Studio Dashboard Extensibility (`GameCore Hub`)
Open via `GameCore -> Dashboard (Hub)` (`Ctrl+Shift+G`).
Any package or game project adds a custom tab by implementing `IGameCoreDashboardTab` in an Editor script — discovered automatically via `TypeCache` with zero central registration edits.
