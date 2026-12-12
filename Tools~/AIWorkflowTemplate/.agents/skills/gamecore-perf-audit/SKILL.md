---
name: gamecore-perf-audit
description: Read-only-first Unity + GameCore performance diagnosis, root-cause reporting, ranked optimization plan with user approval gate (NEVER auto-edits before presenting findings and getting approval), followed by targeted fixes and Before/After verification.
---

# GameCore Performance Audit & Optimization Skill

Use this skill whenever the user reports **FPS drops, lag, stutter, GC spikes, high Draw Calls, UI Canvas rebuilds**, or asks to **check/audit/optimize game performance**.

> **NON-NEGOTIABLE RULES:**
> 1. **MEASURE BEFORE GUESSING:** Always run static audit + live runtime profiling first.
> 2. **DIAGNOSE & PLAN FIRST — NEVER AUTO-EDIT!** Do **NOT** modify any C# script, `.mat`, `.prefab`, `.asset`, or run `AutoFixSafeIssues()` until you have presented all discovered issues, ranked them by measured impact, proposed a clear optimization plan with trade-offs, and **received explicit user approval** on which items to apply (unless the user explicitly instructed "tự sửa luôn / auto-fix without asking").
> 3. **SCOPE DISCIPLINE:** Only implement the exact items the user approves — never sneak in unrequested refactors or fix everything blindly.

---

## Stage 1 — Read-Only Static Audit (< 1 second)
Run read-only scanners to gather objective baseline findings across the repository:
1. **CLI Static Scanner** (read-only, 0 dependencies):
   ```bash
   python tools/perf-audit.py --root .
   ```
   Detects `MAT001` (GPU Instancing OFF), `UI001` (UI `Outline` 5x vertex bloat), `UI002` (`sizeDelta` in per-frame loops), `UI003` (large UI prefab missing Sub-Canvas), `CPU001` (stray `MonoBehaviour.Update`), `CPU002` (hot-path `GetComponent`/`Find`/`Camera.main`), `CPU003` (LINQ in Tick), `CPU004` (`AutoSave.MarkDirty` lambda), `POOL001` (`MaxSize < PrewarmCount`), `POOL002` (`new GameObject` in `OnDestroy`).
   Lookups found directly in `Tick`/`Update` are CRITICAL; the same lookups inside a helper method reached from a tick are WARN (confirm the helper really runs every frame). `MAT001` is skipped on URP/HDRP. A result of `EMPTY` means nothing was scanned, not that the project is clean. Add `--include-packages` to scan embedded packages too.
2. **Unity Editor Read-Only Audit** (via Unity MCP `execute_code` — **DO NOT** call `AutoFixSafeIssues` yet!):
   ```csharp
   var report = GameCore.Editor.Performance.ProjectPerformanceAuditor.RunAudit("Assets");
   ```

---

## Stage 2 — Read-Only Live Runtime Profiling
Connect to the active Unity Editor via `unityMCP` (`set_active_instance` first if multiple instances are open) and sample **40–60 PlayMode frames** without modifying project files:

1. **Separate `EditorLoop` from `PlayerLoop`!**
   - Sample `ProfilerRecorder`: `Main Thread`, `EditorLoop`, `PlayerLoop`, `Update.ScriptRunBehaviourUpdate`, `Canvas.BuildBatch`, `Canvas.RenderOverlays`, `Camera.Render`, `GC Allocated In Frame`.
   - If `Main Thread = 12ms` while `PlayerLoop = 3ms`, explicitly tell the user that **~9ms is Editor overhead** (`SceneView`, `ProfilerWindow`, `Inspector`) and not a game code bug.
2. **Inspect Render Batching (`UnityStats`)**:
   - Record `DrawCalls`, `Batches`, `SetPassCalls`, `InstancedBatched`, `DynamicBatched`, `ShadowCasters`, `Triangles`.
3. **Inspect UI Canvas Health**:
   - Count `enabledGraphics / totalGraphics` per active `Canvas`. Flag Canvases with high enabled graphic counts being dirtied every frame.
4. **Inspect Hot-Loop CPU & GC (`System.Diagnostics.Stopwatch`)**:
   - Time key simulation loops (`RebuildSpatialGrid`, `UpdateEnemies`, `UpdateBullets`, `UpdateGems`, `ComboFx.Tick`) and check `GC.GetTotalMemory(false)` delta across 50 ticks.

---

## Stage 3 — Present Issues & Optimization Plan (**MANDATORY APPROVAL GATE**)

**STOP HERE before editing ANY file.** Present a structured, concise diagnostic report to the user:

### Required Report Structure
1. **Baseline Snapshot (Measured Numbers):**
   - `Main Thread ms`, `PlayerLoop ms`, `EditorLoop ms`, `DrawCalls`, `Batches`, `SetPass`, `InstancedBatched`, `GC KB/frame`, `Enabled UI Graphics`, and `perf-audit.py` Health Score.
2. **Ranked Issues Found (Ordered by Impact: Critical → High → Medium → Low):**
   For each issue `#1, #2, #3, ...`:
   - **Symptom & Evidence:** exact metric + clickable `file:line`.
   - **Root Cause:** why it slows down CPU/GPU/UI/GC.
   - **Proposed Fix & Trade-offs:** concrete GameCore solution + any visual/behavioral trade-off (e.g., shader change, shadow removal, HUD refresh throttle).
   - **Expected Gain:** rough expected reduction in ms / Draw Calls / GC.
3. **Explicit Selection Prompt:**
   Ask the user which items they want to execute (e.g., *"Bạn muốn mình triển khai mục nào (#1, #2, #3), làm toàn bộ, hay bỏ qua mục nào?"*).

> **Do NOT proceed to Stage 4 until the user confirms which items to implement.**

---

## Stage 4 — Implement Approved Items Only (GameCore Optimization Catalog)

Apply **only the items approved by the user**, choosing from these proven GameCore patterns:

### A. Rendering & GPU Instancing
- Enable `enableInstancing = true` on non-UI/particle materials (or via `ProjectPerformanceAuditor.AutoFixSafeIssues()`).
- **Built-in RP + `MaterialPropertyBlock`:** switch entity materials from `Standard` to **`GameCore/InstancedLit`** (import the package sample "Shader - Instanced Lit (Built-in Render Pipeline)", `Samples~/Shader_InstancedLit`) so per-instance `_Color`/`_EmissionColor` tints batch into 1–2 GPU-Instanced Draw Calls.
- Disable `ShadowCastingMode` and unused `Collider`/`Rigidbody` on high-count pooled prefabs (`MaxSize >= 50`).

### B. UI & Canvas Rebuild Elimination
- Isolate dynamic sub-trees with **`UIViewBase.IsolateDynamicContainer(RectTransform)`** (keep `GraphicRaycaster` only where input is needed).
- Set `.enabled = false` on empty/transparent tile overlays, badges, highlights, and unused text labels.
- Coalesce rapid HUD updates with **`UIPresenterBase.MarkDirty(immediate)`** + **`ConsumeDirty(dt, 0.08f)`** + per-field dirty checks.
- Replace heavy 4-pass `Outline` (5× verts) with `Shadow` (2× verts); fade with `CanvasRenderer.SetAlpha()`.
- Render high-count UI FX (50–300 sparks/beams/lightning) in **1 single `MaskableGraphic` custom mesh** sharing 1 texture atlas instead of hundreds of `Image` GameObjects.

### C. CPU Simulation & Zero-GC Hot Paths
- Inherit pooled visuals from **`PooledEntityBase`** (`CachedTransform`, `CachedPos`, `CachedRot`, `IsActiveInSim`, `SetPositionFast`, `SetPoseFast`, dirty-checked `SetTint`).
- Replace `List.Contains` / `List.RemoveAt` with **`SwapBackList<T>`** + `ISwapBackItem` (never reset `SwapIndex` in `OnDespawned()` when using `PoolLimitMode.RecycleOldest`).
- Replace O(N²) scans with **`GameCore.Kernel.SpatialHashGrid2D`**.
- Move stray `MonoBehaviour.Update()` to `UpdateManagerHub` / `ITickable` / `ManagedBehaviour` or `JobTransformBehaviour<TData, TJob>` + Burst.
- Use **`IAutoSaveService.RegisterSource`** + 0-GC **`MarkDirty(key)`**.
- Keep **`ObjectPool<T>.EnsureMinMaxCapacity`** and teardown guards (`IsTearingDown`) intact so `OnDestroy` never leaks `[GameCore.PoolRoot]`.

---

## Stage 5 — Before / After Verification Gate
After implementing the approved items:
1. Re-run the **exact same** `ProfilerRecorder` + `UnityStats` + `Stopwatch` measurement from Stage 2.
2. Re-run `python tools/perf-audit.py --root .` and `python tools/depgraph.py --root . --check` (**0 Errors**).
3. Verify Unity Console has **0 errors, 0 warnings** (`read_console`) and EditMode tests **PASS** (`run_tests`).
4. Present a **Before vs After** table comparing every measured metric with clickable `file:line` references for only the approved changes.
