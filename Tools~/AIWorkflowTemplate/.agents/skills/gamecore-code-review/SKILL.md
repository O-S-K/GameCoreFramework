---
name: gamecore-code-review
description: Mandatory pre-done architecture, Zero-GC performance, UpdateManager, UI CanvasScaler, Security, and test checklist for GameCore Unity projects.
---

# GameCore Code Review Checklist

Run this checklist **before marking any implementation or refactor task done**.

## 1. Architecture & Layer Boundaries
- [ ] Run `python tools/depgraph.py --root . --check` — **0 Errors**.
- [ ] No upward dependencies (`L0 -> L1`, `L1 -> L2`, `L2 -> L4`).
- [ ] No cross-package coupling among `L2` domain packages (`Security`, `Debug`, `UIAnimation`).
- [ ] No Runtime assembly references an Editor assembly.
- [ ] New services expose an interface in `Abstractions` and resolve via DI / `Core.*`.

## 2. Performance & Zero-GC Hot Paths
- [ ] Zero `MonoBehaviour.Update / FixedUpdate / LateUpdate` added to gameplay or UI scripts (use `ManagedBehaviour`, `ITickable`, or `JobTransformBehaviour`).
- [ ] Zero LINQ (`Where`, `Select`, `ToList`, `Any`) inside per-frame ticks, input, collisions, or pooling.
- [ ] Zero per-frame allocations (`new List<>`, `string` concatenation, `BitConverter.GetBytes`, uncached `Shader.PropertyToID`).
- [ ] Blittable structs (`byte`, not `bool`) inside Unity C# Jobs (`NativeArray<T>`).
- [ ] Pooled objects reset all state cleanly on `OnSpawn` / `OnDespawn` and use generation-safe handles.

## 3. UI & Mobile UX Rules
- [ ] `CanvasScaler.matchWidthOrHeight` is strictly `0` or `1` with iPad aspect handling (NEVER `0.5`).
- [ ] MVP split respected (`View : UIViewBase` contains zero business logic).
- [ ] `UIAnimator` animates `Transform` / `CanvasGroup` only (0 Layout-Rebuild warnings).
- [ ] Interactive buttons have `UIButtonJuice`; lists >15 items use `VirtualScrollView`.

## 4. Security & Release Hygiene
- [ ] No plaintext encryption keys, webhook URLs, or passwords committed to code/scenes/Resources.
- [ ] Sensitive runtime values (currency, HP, score) use `ProtectedInt` / `ProtectedFloat` / `ProtectedLong` when Security is active.
- [ ] Debug code guarded by `#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR`.

## 5. Verification Gate
- [ ] Unity Editor console has **0 errors, 0 warnings** (`read_console`).
- [ ] All relevant EditMode / PlayMode unit tests PASS (`run_tests`).
- [ ] `git status` and `git diff` contain ONLY files intentionally touched for this task.
