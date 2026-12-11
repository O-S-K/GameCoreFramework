#!/usr/bin/env python3
"""
GameCore Portable AI Workflow & Architecture Guard Installer (init-game-project.py)

Bootstraps any Unity project with:
  - AGENTS.md (single source of truth) + CLAUDE.md (@AGENTS.md) + .cursor/rules/gamecore.mdc
  - Docs/ARCHITECTURE.md, Docs/CONVENTIONS.md, Docs/plans/README.md, Docs/DEPENDENCY_GRAPH.md
  - .claude/settings.json (shared permissions + hooks)
  - tools/depgraph.py + tools/hooks/session-start.mjs + tools/hooks/suggest-skill.mjs
  - 6 GameCore skills installed into BOTH .agents/skills/ (Antigravity) AND .claude/skills/ (Claude Code)
  - Optional Git pre-commit architecture guard hook (--install-git-hook)

Usage:
  python init-game-project.py --target <UnityProjectRoot> [--force] [--install-git-hook]
"""

import argparse
import shutil
import subprocess
import sys
from pathlib import Path


def copy_file(src: Path, dst: Path, force: bool, counters: dict):
    dst.parent.mkdir(parents=True, exist_ok=True)
    if dst.exists() and not force:
        counters["skipped"] += 1
        return
    shutil.copy2(src, dst)
    counters["copied"] += 1


def copy_tree(src_dir: Path, dst_dir: Path, force: bool, counters: dict):
    for p in src_dir.rglob("*"):
        if p.is_file():
            rel = p.relative_to(src_dir)
            copy_file(p, dst_dir / rel, force, counters)


def main():
    parser = argparse.ArgumentParser(description="Initialize GameCore AI Workflow Harness in a Unity project")
    parser.add_argument("--target", required=True, help="Target Unity project root directory")
    parser.add_argument("--force", action="store_true", help="Overwrite existing harness files")
    parser.add_argument("--install-git-hook", action="store_true", help="Install Git pre-commit depgraph guard")
    args = parser.parse_args()

    tools_dir = Path(__file__).resolve().parent
    template_dir = tools_dir / "AIWorkflowTemplate"
    target = Path(args.target).resolve()

    if not template_dir.is_dir():
        print(f"[init-game-project] ERROR: Template dir not found: {template_dir}", file=sys.stderr)
        sys.exit(1)

    target.mkdir(parents=True, exist_ok=True)
    counters = {"copied": 0, "skipped": 0}

    # 1. Copy entire template (AGENTS.md, CLAUDE.md, .cursor, Docs, .claude/settings.json, tools/hooks, .agents/skills)
    copy_tree(template_dir, target, args.force, counters)

    # 2. Mirror .agents/skills -> .claude/skills so Claude Code discovers them natively too
    agents_skills = template_dir / ".agents" / "skills"
    if agents_skills.is_dir():
        copy_tree(agents_skills, target / ".claude" / "skills", args.force, counters)

    # 3. Copy tools/depgraph.py, tools/perf-audit.py, and tools/pre-commit
    copy_file(tools_dir / "depgraph.py", target / "tools" / "depgraph.py", args.force, counters)
    copy_file(tools_dir / "perf-audit.py", target / "tools" / "perf-audit.py", args.force, counters)
    copy_file(tools_dir / "pre-commit", target / "tools" / "pre-commit", args.force, counters)

    # 4. Ensure Docs/plans/archive/.gitkeep exists
    archive_keep = target / "Docs" / "plans" / "archive" / ".gitkeep"
    if not archive_keep.exists():
        archive_keep.parent.mkdir(parents=True, exist_ok=True)
        archive_keep.write_text("", encoding="utf-8")

    # 5. Optionally install Git pre-commit hook
    if args.install_git_hook:
        git_hooks = target / ".git" / "hooks"
        if git_hooks.is_dir():
            shutil.copy2(tools_dir / "pre-commit", git_hooks / "pre-commit")
            print(f"[init-game-project] Installed Git pre-commit hook -> {git_hooks / 'pre-commit'}")
        else:
            print(f"[init-game-project] WARN: No .git/hooks found in {target}; skipped Git hook.")

    # 6. Generate fresh Docs/DEPENDENCY_GRAPH.md using depgraph.py
    depgraph = target / "tools" / "depgraph.py"
    if depgraph.is_file():
        res = subprocess.run(
            [sys.executable, str(depgraph), "--root", str(target), "--write", str(target / "Docs" / "DEPENDENCY_GRAPH.md")],
            capture_output=True,
            text=True,
        )
        print(res.stdout.strip())
        if res.stderr.strip():
            print(res.stderr.strip(), file=sys.stderr)

    print(f"[init-game-project] Done for {target} | Copied={counters['copied']} | Skipped(existing)={counters['skipped']}")


if __name__ == "__main__":
    main()
