---
name: gamecore-feature-workflow
description: End-to-end feature development process for GameCore Unity projects — brainstorm options, write dated spec/plan with file:line citations, TDD EditMode tests, implement, and verify via Unity MCP + code review.
---

# GameCore Feature Workflow

Use this skill whenever building a new feature, module, or non-trivial refactor on a GameCore Unity project.

## Step 1 — Ground Context (No Blind Exploration)
1. Read `AGENTS.md`, `Docs/ARCHITECTURE.md`, and `Docs/CONVENTIONS.md`.
2. Check `Docs/DEPENDENCY_GRAPH.md` to confirm which layer (L0–L4) the new feature belongs to.

## Step 2 — Brainstorm (Developer Decision Gate)
Present **2–3 concrete architectural options** as a concise comparison table:
- Approach summary
- Performance / GC & Complexity trade-offs
- Recommended option (and why)

Wait for the developer to pick an option before drafting the detailed plan.

## Step 3 — Dated Plan (`Docs/plans/YYYY-MM-DD-<slug>.md`)
Create a plan file citing exact `file:line` for every existing API or hook you will touch:
- Goal & Non-Goals
- Files to create / modify (grouped by assembly)
- Verification strategy (EditMode tests + PlayMode/MCP checks)
- Update the index table in `Docs/plans/README.md`.

Wait for developer approval before coding large features.

## Step 4 — Tests First (TDD)
- Write EditMode NUnit tests covering core logic, boundary conditions, failure paths, and 0-GC invariants where applicable.
- Keep pure logic decoupled from `MonoBehaviour` so tests run fast in EditMode.

## Step 5 — Implement Cleanly
- Follow `Docs/CONVENTIONS.md` (zero stray `MonoBehaviour.Update()`, 0-GC hot paths, interface-backed `Core.*` services).
- For any `.prefab`, `.unity`, or `.asset` changes, operate via **Unity MCP** (never hand-edit YAML).

## Step 6 — Mandatory Verification & Handoff
1. Run `refresh_unity` and `read_console` → **0 errors, 0 warnings**.
2. Run EditMode test suite via Unity MCP → **100% PASS**.
3. Run `python tools/depgraph.py --root . --check` → **0 architecture errors**.
4. Execute `gamecore-code-review` checklist before reporting done.
5. Move finished plan to `Docs/plans/archive/` when merged.
