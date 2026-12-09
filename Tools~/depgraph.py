#!/usr/bin/env python3
"""
GameCore Architecture & Dependency Guard (depgraph.py)
Zero third-party dependencies (Python 3.8+ standard library only).

Enforces:
  1. Strict downward-only architectural layers (L0 -> L4) across all .asmdef files
  2. Zero cross-package coupling among L2 standalone domain packages
  3. Zero circular assembly dependencies (DFS cycle check)
  4. Zero Runtime -> Editor references
  5. Zero stray MonoBehaviour.Update/FixedUpdate/LateUpdate outside engine drivers
  6. Package completeness (package.json + README.md)

Usage:
  python depgraph.py --root <UnityProjectOrPackageRoot> --check
  python depgraph.py --root <UnityProjectRoot> --write Docs/DEPENDENCY_GRAPH.md
  python depgraph.py --root <UnityProjectRoot> --check --json
"""

import argparse
import json
import os
import re
import sys
from collections import defaultdict
from pathlib import Path

LAYER_NAMES = {
    0: "L0_Kernel",
    1: "L1_FrameworkModules",
    2: "L2_DomainPackages",
    3: "L3_EditorTooling",
    4: "L4_GameAssemblies",
    99: "Tests",
}

EXPLICIT_LAYERS = {
    "GameCore.Core": 0,
    "GameCore.Core.Burst": 0,
    "GameCore.Modules": 1,
    "GameCore.UI.DOTween": 1,
    "GameCore.Security": 2,
    "GameCore.Debug": 2,
    "GameCore.UIAnimation": 2,
}

UPDATE_DRIVER_ALLOWLIST = {
    "TickRunner.cs",
    "UpdateManagerHub.cs",
    "UIAnimationRunner.cs",
    "UIRoot.cs",
    "DebugOverlayBehaviour.cs",
    "DebugConsoleTab.cs",
    "DebugUIFactory.cs",
    "DebugObjectPicker.cs",
    "DebugWindowControls.cs",
    "AppBootstrapper.cs",
    "UpdateManagerBenchmark.cs",
    "FpsPlayerController.cs",
}

UPDATE_METHOD_REGEX = re.compile(
    r"^\s*(?:private|protected|public|internal)?\s*void\s+(Update|FixedUpdate|LateUpdate)\s*\(\s*\)",
    re.MULTILINE,
)

SKIP_DIRS = {"Library", "Temp", "Logs", "obj", ".git", ".idea", "Builds", "Samples~", "node_modules"}


def classify_layer(name: str, data: dict) -> int:
    if name in EXPLICIT_LAYERS:
        return EXPLICIT_LAYERS[name]
    defines = data.get("defineConstraints") or []
    if "UNITY_INCLUDE_TESTS" in defines or ".Tests." in name or name.endswith("Tests") or "PlayModeTests" in name:
        return 99
    platforms = data.get("includePlatforms") or []
    if platforms == ["Editor"] or name.endswith(".Editor"):
        return 3
    return 4


def resolve_scan_roots(root: Path) -> list:
    roots = [root]
    manifest = root / "Packages" / "manifest.json"
    if manifest.is_file():
        try:
            mdata = json.loads(manifest.read_text(encoding="utf-8-sig"))
            for pkg_name, val in (mdata.get("dependencies") or {}).items():
                if isinstance(val, str) and val.startswith("file:"):
                    rel = val[len("file:"):]
                    pkg_path = (manifest.parent / rel).resolve()
                    if pkg_path.is_dir() and pkg_path not in roots:
                        roots.append(pkg_path)
        except Exception:
            pass
    return roots


def scan_assemblies(roots: list) -> dict:
    assemblies = {}
    for scan_root in roots:
        for dirpath, dirnames, filenames in os.walk(scan_root):
            dirnames[:] = [d for d in dirnames if d not in SKIP_DIRS]
            for fn in filenames:
                if not fn.endswith(".asmdef"):
                    continue
                full = Path(dirpath) / fn
                try:
                    data = json.loads(full.read_text(encoding="utf-8-sig"))
                except Exception as ex:
                    print(f"[depgraph] Failed to parse {full}: {ex}", file=sys.stderr)
                    continue
                name = data.get("name") or full.stem
                layer = classify_layer(name, data)
                refs = [r for r in (data.get("references") or []) if not r.startswith("GUID:")]
                assemblies[name] = {
                    "name": name,
                    "path": str(full),
                    "layer": layer,
                    "layerName": LAYER_NAMES[layer],
                    "references": refs,
                    "isEditor": (data.get("includePlatforms") or []) == ["Editor"],
                }
    return assemblies


def detect_cycles(assemblies: dict) -> list:
    visited = set()
    in_stack = set()
    path = []
    cycles = []

    def dfs(node: str):
        visited.add(node)
        in_stack.add(node)
        path.append(node)
        for ref in assemblies[node]["references"]:
            if ref not in assemblies:
                continue
            if ref not in visited:
                dfs(ref)
            elif ref in in_stack:
                idx = path.index(ref)
                cycles.append(path[idx:] + [ref])
        path.pop()
        in_stack.remove(node)

    for name in sorted(assemblies.keys()):
        if name not in visited:
            dfs(name)
    return cycles


def check_architecture(roots: list, assemblies: dict) -> dict:
    errors = []
    warnings = []

    # 1. Cycle detection
    for cyc in detect_cycles(assemblies):
        errors.append({
            "code": "ARCH001",
            "message": f"Circular dependency detected: {' -> '.join(cyc)}",
        })

    # 2. Layer direction & cross-package isolation
    for name, info in sorted(assemblies.items()):
        src_layer = info["layer"]
        if src_layer == 99:
            continue  # Tests may reference any layer under test

        for ref in info["references"]:
            if ref not in assemblies:
                continue  # External Unity/UniTask/TMP assembly
            tgt = assemblies[ref]
            tgt_layer = tgt["layer"]

            if tgt_layer == 99:
                errors.append({
                    "code": "ARCH002",
                    "message": f"Non-test assembly '{name}' cannot reference test assembly '{ref}'.",
                })
                continue

            if not info["isEditor"] and tgt["isEditor"]:
                errors.append({
                    "code": "ARCH003",
                    "message": f"Runtime assembly '{name}' cannot reference Editor assembly '{ref}'.",
                })
                continue

            if src_layer == 2 and tgt_layer == 2 and name != ref:
                errors.append({
                    "code": "ARCH004",
                    "message": f"L2 domain package '{name}' cannot depend on sibling L2 package '{ref}' (must stay decoupled).",
                })
                continue

            if src_layer < 3 and tgt_layer > src_layer:
                errors.append({
                    "code": "ARCH005",
                    "message": f"Upward layer dependency forbidden: '{name}' ({info['layerName']}) -> '{ref}' ({tgt['layerName']}).",
                })
            elif src_layer == 3 and tgt_layer == 4:
                # Game Editor referencing Game Runtime is allowed if naming shares prefix, otherwise warn
                if not name.startswith(ref.split(".")[0]):
                    warnings.append({
                        "code": "ARCH101",
                        "message": f"Editor assembly '{name}' references Game assembly '{ref}'. Verify intentional.",
                    })

    # 3. Package completeness (package.json + README.md)
    for scan_root in roots:
        pj = scan_root / "package.json"
        if pj.is_file():
            readme = scan_root / "README.md"
            if not readme.is_file():
                errors.append({
                    "code": "PKG001",
                    "message": f"UPM package at '{scan_root}' is missing README.md.",
                })

    # 4. Runtime MonoBehaviour.Update() hygiene check
    for scan_root in roots:
        for dirpath, dirnames, filenames in os.walk(scan_root):
            dirnames[:] = [d for d in dirnames if d not in SKIP_DIRS and d not in ("Editor", "Tests", "PlayModeTests", "Benchmarks")]
            for fn in filenames:
                if not fn.endswith(".cs") or fn in UPDATE_DRIVER_ALLOWLIST:
                    continue
                full = Path(dirpath) / fn
                try:
                    text = full.read_text(encoding="utf-8-sig")
                except Exception:
                    continue
                if "MonoBehaviour" not in text and "UIViewBase" not in text:
                    continue
                for m in UPDATE_METHOD_REGEX.finditer(text):
                    line_no = text.count("\n", 0, m.start()) + 1
                    warnings.append({
                        "code": "PERF001",
                        "message": f"Stray Unity '{m.group(1)}()' in {full}:{line_no}. Prefer ManagedBehaviour / ITickable / JobTransformBehaviour.",
                    })

    return {
        "ok": len(errors) == 0,
        "assemblyCount": len(assemblies),
        "errorCount": len(errors),
        "warningCount": len(warnings),
        "errors": errors,
        "warnings": warnings,
        "assemblies": assemblies,
    }


def render_markdown(report: dict) -> str:
    assemblies = report["assemblies"]
    by_layer = defaultdict(list)
    for name, info in sorted(assemblies.items()):
        by_layer[info["layer"]].append(info)

    lines = [
        "# GameCore Dependency Graph",
        "",
        "> Auto-generated by `tools/depgraph.py --write`. Do not edit manually.",
        "",
        f"- **Total Assemblies:** {report['assemblyCount']}",
        f"- **Architecture Errors:** {report['errorCount']}",
        f"- **Warnings:** {report['warningCount']}",
        "",
        "## Dependency Diagram (Downward-Only)",
        "",
        "```mermaid",
        "flowchart TD",
    ]

    for layer_id in sorted(by_layer.keys()):
        if layer_id == 99:
            continue
        lines.append(f'    subgraph {LAYER_NAMES[layer_id]}["{LAYER_NAMES[layer_id]}"]')
        for info in by_layer[layer_id]:
            nid = info["name"].replace(".", "_")
            lines.append(f'        {nid}["{info["name"]}"]')
        lines.append("    end")

    for name, info in sorted(assemblies.items()):
        if info["layer"] == 99:
            continue
        src_id = name.replace(".", "_")
        for ref in info["references"]:
            if ref in assemblies and assemblies[ref]["layer"] != 99:
                tgt_id = ref.replace(".", "_")
                lines.append(f"    {src_id} --> {tgt_id}")

    lines.extend([
        "```",
        "",
        "## Assembly Layer Matrix",
        "",
        "| Assembly | Layer | Internal References |",
        "|---|---|---|",
    ])

    for name, info in sorted(assemblies.items(), key=lambda kv: (kv[1]["layer"], kv[0])):
        internal_refs = [r for r in info["references"] if r in assemblies]
        ref_str = ", ".join(f"`{r}`" for r in internal_refs) if internal_refs else "*(none)*"
        lines.append(f"| `{name}` | `{info['layerName']}` | {ref_str} |")

    lines.append("")
    return "\n".join(lines)


def main():
    parser = argparse.ArgumentParser(description="GameCore Architecture & Dependency Guard")
    parser.add_argument("--root", default=".", help="Unity project or package root directory")
    parser.add_argument("--extra-root", action="append", default=[], help="Additional package root(s) to include")
    parser.add_argument("--check", action="store_true", help="Exit non-zero if any architecture error is found")
    parser.add_argument("--write", default="", help="Write Mermaid dependency graph markdown to this path")
    parser.add_argument("--json", action="store_true", help="Print JSON report to stdout")
    args = parser.parse_args()

    roots = resolve_scan_roots(Path(args.root).resolve())
    for er in args.extra_root:
        p = Path(er).resolve()
        if p.is_dir() and p not in roots:
            roots.append(p)

    assemblies = scan_assemblies(roots)
    report = check_architecture(roots, assemblies)

    if args.write:
        out_path = Path(args.write)
        if not out_path.is_absolute():
            out_path = Path(args.root).resolve() / out_path
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(render_markdown(report), encoding="utf-8")

    if args.json:
        print(json.dumps(report, indent=2))
    else:
        status = "PASS" if report["ok"] else "FAIL"
        print(f"[depgraph] {status} | Assemblies={report['assemblyCount']} | Errors={report['errorCount']} | Warnings={report['warningCount']}")
        for e in report["errors"]:
            print(f"  ERROR [{e['code']}] {e['message']}")
        for w in report["warnings"]:
            print(f"  WARN  [{w['code']}] {w['message']}")

    if args.check and not report["ok"]:
        sys.exit(1)


if __name__ == "__main__":
    main()
