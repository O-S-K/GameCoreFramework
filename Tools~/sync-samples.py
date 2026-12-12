#!/usr/bin/env python3
"""
Keeps the package samples (Samples~/Demo_*) identical to the demos developed in the GameCoreDemos project.

The demos are edited in <GameCoreDemos>/Assets/Samples/Demo_*; Unity never writes those edits back into the
package's Samples~ folder, so the two copies drift apart unless they are synced before a release.

Usage (run from the framework repo root):
  python Tools~/sync-samples.py --demos ../GameCoreDemos            # copy demos project -> Samples~
  python Tools~/sync-samples.py --demos ../GameCoreDemos --check    # exit 1 if they differ, change nothing
  python Tools~/sync-samples.py --demos ../GameCoreDemos --reverse  # copy Samples~ -> demos project
"""

import argparse
import filecmp
import shutil
import sys
from pathlib import Path
from typing import Dict, List, Tuple


def list_files(base: Path) -> Dict[str, Path]:
    return {str(p.relative_to(base)).replace("\\", "/"): p for p in base.rglob("*") if p.is_file()}


def diff_trees(src: Path, dst: Path) -> Tuple[List[str], List[str], List[str]]:
    """Returns (missing in dst, different, only in dst), as relative paths."""
    s, d = list_files(src), (list_files(dst) if dst.is_dir() else {})
    missing = sorted(k for k in s if k not in d)
    changed = sorted(k for k in s if k in d and not filecmp.cmp(s[k], d[k], shallow=False))
    extra = sorted(k for k in d if k not in s)
    return missing, changed, extra


def main() -> int:
    parser = argparse.ArgumentParser(description="Sync GameCore demo samples between GameCoreDemos and Samples~")
    parser.add_argument("--demos", required=True, help="Path to the GameCoreDemos Unity project")
    parser.add_argument("--package", default=".", help="Path to the framework repo (default: current directory)")
    parser.add_argument("--check", action="store_true", help="Only report differences; exit 1 if any")
    parser.add_argument("--reverse", action="store_true", help="Copy Samples~ into the demos project instead")
    args = parser.parse_args()

    demos_samples = Path(args.demos).resolve() / "Assets" / "Samples"
    package_samples = Path(args.package).resolve() / "Samples~"
    if not demos_samples.is_dir():
        print(f"[sync-samples] ERROR: {demos_samples} not found", file=sys.stderr)
        return 2
    if not package_samples.is_dir():
        print(f"[sync-samples] ERROR: {package_samples} not found", file=sys.stderr)
        return 2

    src_root, dst_root = (package_samples, demos_samples) if args.reverse else (demos_samples, package_samples)
    # Only folders that exist on BOTH sides and are named Demo_* are synced; other samples are left alone.
    names = sorted(p.name for p in src_root.iterdir() if p.is_dir() and p.name.startswith("Demo_") and (dst_root / p.name).is_dir())
    if not names:
        print("[sync-samples] ERROR: no Demo_* folder exists on both sides", file=sys.stderr)
        return 2

    total = 0
    for name in names:
        src, dst = src_root / name, dst_root / name
        missing, changed, extra = diff_trees(src, dst)
        # A .meta that only exists in the destination belongs to a file Unity created there; never delete metas of kept files.
        extra = [k for k in extra if not (k.endswith(".meta") and (dst / k[:-5]).exists() and (src / k[:-5]).exists())]
        count = len(missing) + len(changed) + len(extra)
        total += count
        print(f"[sync-samples] {name}: {len(missing)} new, {len(changed)} changed, {len(extra)} stale")
        for label, items in (("new", missing), ("changed", changed), ("stale", extra)):
            for k in items:
                print(f"    {label:8s} {k}")
        if args.check:
            continue
        for k in missing + changed:
            target = dst / k
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(src / k, target)
        for k in extra:
            (dst / k).unlink()

    if args.check:
        print(f"[sync-samples] {'IN SYNC' if total == 0 else 'OUT OF SYNC'} ({total} difference(s))")
        return 1 if total else 0
    print(f"[sync-samples] Done: {total} file(s) updated.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
