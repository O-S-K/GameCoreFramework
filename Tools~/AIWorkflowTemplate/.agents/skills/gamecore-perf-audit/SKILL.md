---
name: gamecore-perf-audit
description: Systematic Unity + GameCore performance profiling, static auditing, bottleneck isolation (EditorLoop vs PlayerLoop, GPU Instancing, UI Canvas Rebuild, GC Alloc, Transform interop, Jobs), and Before/After verification playbook.
---

# GameCore Performance Audit & Optimization Skill

Use this skill whenever the user reports **FPS drops, lag, stutter, GC spikes, high Draw Calls, UI Canvas rebuilds**, or asks to **audit/optimize game performance**.

> **Golden Rule:** NEVER optimize blindly. Always **measure first** (Static Audit + Live `ProfilerRecorder` + `UnityStats`), isolate the #1 bottleneck, apply the matching GameCore optimization pattern, and **re-measure Before vs After**.

---

## Stage 1 — Fast Static Audit (< 1 second)
Run BOTH static scanners first to catch obvious FPS killers across the entire repo:
1. **CLI Static Scanner** (0 dependencies):
   ```bash
   python tools/perf-audit.py --root .
   ```
   Checks `MAT001` (GPU Instancing OFF), `UI001` (UI `Outline` 5x vertex bloat), `UI002` (`sizeDelta` in per-frame loops), `UI003` (large UI prefab missing Sub-Canvas), `CPU001` (stray `MonoBehaviour.Update`), `CPU002` (hot-path `GetComponent`/`Find`/`Camera.main`), `CPU003` (LINQ in Tick), `CPU004` (`AutoSave.MarkDirty` lambda), `POOL001` (`MaxSize < PrewarmCount`), `POOL002` (`new GameObject` in `OnDestroy`).
2. **Unity Editor Auditor** (via Unity MCP `execute_code` or `GameCore Hub -> Performance & Tiers`):
   ```csharp
   var report = GameCore.Editor.Performance.ProjectPerformanceAuditor.RunAudit("Assets");
   // Optional safe 1-click fix for GPU Instancing + PoolCatalog caps:
   int fixedCount = GameCore.Editor.Performance.ProjectPerformanceAuditor.AutoFixSafeIssues("Assets");
   ```

---

## Stage 2 — Live Runtime Profiling (Measure Before Guessing!)
Connect to the active Unity Editor via `unityMCP` (`set_active_instance` first if multiple Unity instances are open!) and sample **40–60 PlayMode frames** using `ProfilerRecorder` + `UnityStats`:

1. **Always separate `EditorLoop` from `PlayerLoop`!**
   - Measure: `Main Thread`, `EditorLoop`, `PlayerLoop`, `Update.ScriptRunBehaviourUpdate`, `Canvas.BuildBatch`, `Canvas.RenderOverlays`, `Camera.Render`, `GC Allocated In Frame`.
   - If `Main Thread = 12ms` while `PlayerLoop = 3ms`, then **~9ms is `EditorLoop`** (open `SceneView` + `ProfilerWindow` + `Inspector`). Tell the user honestly to test with **Maximize on Play** or a real build!
2. **Inspect Render Batching (`UnityStats`)**:
   - Check `DrawCalls`, `Batches`, `SetPassCalls`, `InstancedBatched`, `DynamicBatched`, `ShadowCasters`, `Triangles`.
   - Red flag: `InstancedBatched == 0` with `DrawCalls > 80` or `SetPassCalls > 50` on horde/bullet/gem scenes.
3. **Inspect UI Canvas Health**:
   - Enumerate all active `Canvas` instances and count `enabledGraphics / totalGraphics` on each.
   - Red flag: a single HUD/Board Canvas holding `> 200 enabledGraphics` while animating moving bars, damage numbers, or particles every frame.
4. **Inspect Hot-Loop CPU Cost (`System.Diagnostics.Stopwatch`)**:
   - Time individual simulation methods (`RebuildSpatialGrid`, `UpdateEnemies`, `UpdateBullets`, `UpdateGems`, `ComboFx.Tick`) across 20–50 iterations AND check `GC.GetTotalMemory(false)` delta across 50 ticks (target: **0 bytes**).

---

## Stage 3 — Targeted GameCore Optimization Recipes (Ranked by ROI)

### A. Rendering & GPU Instancing
- **Enable GPU Instancing** on all non-UI/non-particle materials (`enableInstancing = true`).
- **Built-in RP + `MaterialPropertyBlock` trap:** Built-in `Standard` shader does NOT GPU-instance `_Color` via `MaterialPropertyBlock` (it splits Draw Calls!). Switch entity materials to **`GameCore/InstancedLit`** (`Runtime/Shaders/GameCoreInstancedLit.shader`), which declares `_Color` & `_EmissionColor` in `UNITY_INSTANCING_BUFFER` — batching 1,000+ tinted/hit-flashing enemies into **1–2 Instanced Draw Calls**.
- **Disable Shadows** (`ShadowCastingMode.Off`) and remove unused `Collider`/`Rigidbody` on high-count pooled entities (`MaxSize >= 50`).

### B. UI & Canvas Rebuild Elimination
- **Isolate Dynamic Containers:** Call `UIViewBase.IsolateDynamicContainer(RectTransform)` on high-frequency moving/fading containers (Damage Numbers, Floating HP Bars, Board Frames, FX layers). Keep `GraphicRaycaster` only where pointer input is needed.
- **Cull Empty Graphics:** Set `.enabled = false` on empty/transparent tile overlays, badges, highlights, and fallback text labels (`Color.clear` still gets iterated and batched by UGUI!).
- **Coalesce Rapid HUD Updates:** Use `UIPresenterBase.MarkDirty(immediate)` + `ConsumeDirty(dt, 0.08f)` (~12Hz) plus per-field change checks in `View.RenderHud(...)` so 50 kills/frame never trigger 100 string allocations and UI text rebuilds.
- **Replace `Outline` with `Shadow`:** `UnityEngine.UI.Outline` emits **5×** vertices per character; `Shadow` emits **2×** (60% fewer vertices). Fade alpha with `CanvasRenderer.SetAlpha()` instead of mutating `Graphic.color`.
- **High-Count UI Particles / Combo FX:** Never animate 50–300 separate UI `Image` GameObjects with `RectTransform.sizeDelta`! Render all sparks, lightning arcs, beams, and shockwaves in **1 single `MaskableGraphic` custom mesh** (`OnPopulateMesh(VertexHelper)`) sharing **1 texture atlas** → **1 GameObject, 1 Graphic, 1 Draw Call, 0 Layout Rebuilds, 0 bytes GC**.

### C. CPU Simulation & Zero-GC Hot Paths
- **Eliminate Transform C++ Interop:** Inherit pooled visuals from **`PooledEntityBase`** (`CachedTransform`, `CachedPos`, `CachedRot`, `IsActiveInSim`, `SetPositionFast`, `SetPoseFast`, dirty-checked `SetTint`). Read `CachedPos` inside inner neighbor/collision loops instead of `transform.position`.
- **O(1) Tracking:** Replace `List.Contains` / `List.RemoveAt` with **`SwapBackList<T>`** + `ISwapBackItem` (safe with `PoolLimitMode.RecycleOldest` — never reset `SwapIndex` in `OnDespawned()`!).
- **O(1) Spatial Queries:** Replace O(N²) scans with **`GameCore.Kernel.SpatialHashGrid2D`** for bullet hits, AoE blasts, chain lightning, and horde separation (cap separation checks to ~12 neighbors).
- **Centralized Ticks & Jobs:** Use `UpdateManagerHub` / `ITickable` / `ManagedBehaviour` instead of per-entity `Update()`, and `JobTransformBehaviour<TData, TJob>` + Burst for 100+ parallel transforms.
- **0-GC AutoSave:** Call `_autoSave.RegisterSource(key, () => data, options)` once at setup, then `_autoSave.MarkDirty(key)` (0 closure allocations).
- **Dynamic Pool Caps:** `ObjectPool<T>.EnsureMinMaxCapacity` prevents `PoolCatalogSO` from silently under-capping runtime stress limits, and `PrefabPoolService.IsTearingDown` prevents respawning `[GameCore.PoolRoot]` inside `OnDestroy()`.

---

## Stage 4 — Before / After Verification Gate
Before finishing any performance optimization task:
1. Re-run the **exact same** `ProfilerRecorder` + `UnityStats` + `Stopwatch` measurement from Stage 2.
2. Re-run `python tools/perf-audit.py --root .` and `python tools/depgraph.py --root . --check` (**0 Errors**).
3. Verify Unity Console has **0 errors, 0 warnings** (`read_console`) and EditMode tests **PASS** (`run_tests`).
4. Report a concise **Before vs After** comparison table citing exact measured numbers (`DrawCalls`, `InstancedBatched`, `Enabled UI Graphics`, `PlayerLoop ms`, `GC KB/frame`) and clickable `file:line` references.
