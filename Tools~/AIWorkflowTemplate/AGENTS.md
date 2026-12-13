# GameCore Project Rules (Single Source of Truth)

> Read by **Antigravity**, **Claude Code** (`CLAUDE.md` imports this), **Cursor**, and **Codex**.
> Keep this file short and high-signal. Deep specifications live in `Docs/ARCHITECTURE.md` and `Docs/CONVENTIONS.md`.

## 1. Required Reading at Session Start
Before exploring the repo, read:
- `Docs/ARCHITECTURE.md` — Layer boundaries (L0–L4), `Core.*` services, Update/Job system, Data pipeline.
- `Docs/CONVENTIONS.md` — Zero-GC rules, UI CanvasScaler 0/1 + iPad rules, naming & testing standards.
- `Docs/DEPENDENCY_GRAPH.md` — Auto-generated assembly graph (regenerate via `python tools/depgraph.py --write Docs/DEPENDENCY_GRAPH.md`).

## 2. Non-Negotiable Architecture Rules
1. **Downward-Only Layers (L0 → L4):**
   - `L0` (`GameCore.Core`) ← `L1` (`GameCore.Modules`) ← `L2` (`Security`, `Debug`, `UIAnimation`) ← `L4` (Game).
   - `L2` packages NEVER reference each other. Runtime NEVER references `Editor`.
   - Run `python tools/depgraph.py --root . --check` before finishing any structural change.
2. **Zero Stray `MonoBehaviour.Update()`:**
   - Never add `Update()`, `FixedUpdate()`, or `LateUpdate()` to gameplay/UI MonoBehaviours.
   - Use `ManagedBehaviour` / `ITickable` / `Core.Tick` for managed logic, or `JobTransformBehaviour<TData, TJob>` for 100+ moving entities.
3. **Zero-GC Hot Paths:**
   - No LINQ, `foreach` over boxed interfaces, `new List<>()`, `string +` formatting, or `BitConverter.GetBytes` inside per-frame ticks, collisions, or object pooling.
4. **UI & Prefab Discipline:**
   - **Never edit `.prefab`, `.unity`, or `.asset` YAML by hand** when Unity MCP is available — always operate through Unity MCP (`manage_gameobject`, `manage_components`, `manage_prefabs`, `execute_code`).
   - Strict `CanvasScaler` match `0` or `1` (+ iPad aspect detection); NEVER `0.5`.
   - Use `UIViewBase` + MVP Presenter + `UIAnimator` + `UIButtonJuice` + `VirtualScrollView` for long lists.
5. **Security & Release Hygiene:**
   - Never commit plaintext encryption keys, webhook URLs, or keystores.
   - Strip `GAMECORE_DEBUG` on Prod builds (enforced by `GameCoreBuildProfileSO` + `SecurityPreBuildAuditor`).

## 3. Standard Feature Development Loop
1. **Brainstorm:** Propose 2–3 architectural options with honest trade-offs; let the developer choose.
2. **Spec & Plan:** Write dated plan in `Docs/plans/YYYY-MM-DD-<slug>.md` citing exact `file:line` references. Wait for approval before coding large features.
3. **Tests First:** Write EditMode NUnit tests for pure logic / data / edge cases before or alongside implementation.
4. **Implement & Verify Live:** Compile cleanly (0 errors, 0 warnings) and run EditMode tests via Unity MCP.
5. **Mandatory Code Review:** Run the `gamecore-code-review` checklist + `python tools/depgraph.py --check` before declaring done.

## 4. Team Skills (`.agents/skills/` & `.claude/skills/`)
- `gamecore-feature-workflow` — End-to-end feature planning, TDD, and handoff.
- `gamecore-perf-audit` — Static (`tools/perf-audit.py`) + live ProfilerRecorder performance audit & GameCore optimization playbook.
- `gamecore-code-review` — Mandatory pre-done architecture, GC, and test checklist.
- `gamecore-ui-screen` — Spec/Figma to MVP View/Presenter + UIAnimator + Prefab via Unity MCP.
- `gamecore-data-table` — CSV / Google Sheets / SheetGuard → Baked `DataTableSO` + validation.
- `gamecore-editor-tools` — Expose game settings in the GameCore Hub with `[GameCoreSettings]`, or build a custom Hub tab / window.
- `gamecore-fix-bugs` — Root-cause tracing (`file:line`), impact analysis, fix options, 1 commit per bug.
- `gamecore-release-check` — Pre-release audit (Prod profile, Security/Obfuz, Performance tiers, depgraph, tests).

## 5. Git & Safety Rules
- Never run `git push --force`, `git reset --hard`, `git clean -fd`, or `git add -A`.
- Stage only files intentionally touched for the current task.
- Never launch a duplicate Unity Editor GUI process via shell; always use Unity MCP on the running Editor.
