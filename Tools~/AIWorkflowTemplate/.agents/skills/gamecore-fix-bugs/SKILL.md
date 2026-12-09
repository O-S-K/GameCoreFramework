---
name: gamecore-fix-bugs
description: Structured bug triage and fixing workflow — classify bug, trace exact root cause (file:line), run impact check, present 1-3 fix options with trade-offs, verify with regression test, and commit cleanly (1 commit per bug).
---

# GameCore Bug Triage & Fix Workflow

Use this skill whenever fixing a bug, exception, device crash, or GitHub Issue.

## Workflow
1. **Fetch & Classify:**
   - Read the bug description / stacktrace / QA Bug Report bundle (`device_info.txt`, `logs.txt`, `core_snapshot.txt`, `hierarchy_dump.txt`).
   - Classify the failure domain: `Logic`, `UI / Prefab`, `Pooling / Lifecycle`, `Security / Obfuz / IL2CPP`, `Data / Save`, or `Performance`.
2. **Trace Exact Root Cause (`file:line`):**
   - Never guess or patch symptoms blindly.
   - Trace the exact call path to the root cause citing `file:line`.
   - Perform an **Impact Check**: list all callers, shared systems, and potential regressions.
3. **Propose 1–3 Fix Options (Developer Decision Gate):**
   - For non-trivial bugs, present 1–3 fix options with pros/cons and risk level; let the developer choose.
   - For obvious 1-line typos/null guards with zero architectural ambiguity, state the root cause clearly and apply directly.
4. **Write Regression Test & Fix:**
   - Add an EditMode (or PlayMode) regression test reproducing the exact bug whenever feasible.
   - Apply the minimal, clean fix respecting `Docs/CONVENTIONS.md`.
5. **Verify & Isolate Commit:**
   - Verify via Unity MCP (`refresh_unity` → `read_console` 0 errors/warnings → `run_tests` PASS).
   - Run `python tools/depgraph.py --root . --check`.
   - Review `git diff` — stage ONLY files relevant to this single bug (1 clean commit per bug).
