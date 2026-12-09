#!/usr/bin/env node
/**
 * GameCore SessionStart Hook (Claude Code / compatible hook runners).
 * Injects short, consistent studio habits at the start of every session without bloating context.
 */

const reminder = [
  "[GameCore Studio Session Rules]",
  "1. Read AGENTS.md, Docs/ARCHITECTURE.md, and Docs/CONVENTIONS.md before exploring.",
  "2. For non-trivial features: brainstorm 2-3 options with trade-offs -> write dated plan in Docs/plans/ citing file:line -> wait for approval.",
  "3. Zero MonoBehaviour.Update() in gameplay/UI (use ManagedBehaviour / ITickable / JobTransformBehaviour). Zero-GC hot paths.",
  "4. Never hand-edit .prefab/.unity/.asset YAML when Unity MCP is available.",
  "5. Before marking done: run `python tools/depgraph.py --root . --check`, EditMode tests via Unity MCP, and `gamecore-code-review`."
].join("\n");

process.stdout.write(reminder + "\n");
