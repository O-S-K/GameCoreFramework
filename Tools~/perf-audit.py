#!/usr/bin/env python3
"""
GameCore Static Performance Auditor (perf-audit.py)
Zero-dependency CLI scanner for Unity + GameCore projects.

Checks:
  - MAT001 [WARN]     Material has GPU Instancing OFF (m_EnableInstancingVariants: 0)
  - UI001  [WARN]     Prefab uses UnityEngine.UI.Outline (5x mesh vertices vs 2x Shadow)
  - UI002  [WARN]     RectTransform.sizeDelta mutated inside per-frame Tick/Update loop
  - UI003  [INFO]     Large UI Prefab (>45 Graphics) without any nested Sub-Canvas
  - CPU001 [WARN]     Stray MonoBehaviour Update/FixedUpdate/LateUpdate outside Kernel/Debug/Tests
  - CPU002 [CRITICAL] GetComponent / FindObjectOfType / GameObject.Find / Camera.main inside Tick/Update
  - CPU003 [WARN]     LINQ calls inside per-frame Tick/Update loop
  - CPU004 [INFO]     Inline lambda in AutoSave.MarkDirty (prefer RegisterSource + 0-GC MarkDirty(key))
  - POOL001 [CRITICAL] PoolCatalogSO entry with MaxSize > 0 and MaxSize < PrewarmCount
  - POOL002 [CRITICAL] new GameObject(...) allocated inside OnDestroy()

Usage:
  python tools/perf-audit.py --root .
  python tools/perf-audit.py --root . --check      # Exit 1 if any CRITICAL issues
  python tools/perf-audit.py --root . --json
  python tools/perf-audit.py --root . --write Docs/PERF_AUDIT.md
"""

import argparse
import json
import re
import sys
from dataclasses import dataclass, asdict
from pathlib import Path
from typing import List

SKIP_DIRS = {"Library", "Temp", "Obj", "Builds", "Logs", ".git", "UserSettings", "PackageCache", "External"}

SKIP_SHADER_GUIDS_OR_NAMES = (
    "UI/", "Sprites/", "Skybox/", "Hidden/", "Particles/", "Legacy Shaders/Particles"
)

TICK_METHOD_RE = re.compile(
    r"\bvoid\s+(Update|LateUpdate|FixedUpdate|Tick|LateTick|FixedTick|UnscaledTick)\s*\([^)]*\)"
)
MONO_UPDATE_RE = re.compile(r"\b(?:private|protected|public|internal)?\s*(?:override\s+|virtual\s+)?void\s+(Update|LateUpdate|FixedUpdate)\s*\(\s*\)")
HOT_LOOKUP_RE = re.compile(r"\b(GetComponent|GetComponents|GetComponentInChildren|FindObjectOfType|FindObjectsOfType|FindFirstObjectByType|FindObjectsByType|GameObject\.Find|Camera\.main)\b")
LINQ_RE = re.compile(r"\.(Where|Select|ToList|ToArray|OrderBy|OrderByDescending|FirstOrDefault|Any|Count)\s*\(")
SIZEDELTA_RE = re.compile(r"\.sizeDelta\s*=")
AUTOSAVE_LAMBDA_RE = re.compile(r"\.MarkDirty\s*\([^;\n]*=>")
ONDESTROY_RE = re.compile(r"\bvoid\s+OnDestroy\s*\(\s*\)")
NEW_GO_RE = re.compile(r"\bnew\s+GameObject\s*\(")


@dataclass
class PerfFinding:
    code: str
    severity: str  # CRITICAL | WARN | INFO
    category: str
    path: str
    line: int
    message: str


def is_skipped_path(p: Path) -> bool:
    return any(part in SKIP_DIRS for part in p.parts)


def is_editor_or_test_script(rel_path: str) -> bool:
    norm = rel_path.replace("\\", "/")
    return (
        "/Editor/" in norm
        or norm.startswith("Editor/")
        or "/Tests/" in norm
        or "/PlayModeTests/" in norm
        or "/Benchmarks/" in norm
    )


def extract_method_body(lines: List[str], start_line_idx: int) -> tuple:
    """Extracts a brace-delimited method body starting at start_line_idx. Returns (body_lines, end_idx)."""
    brace_depth = 0
    started = False
    collected = []
    for idx in range(start_line_idx, min(len(lines), start_line_idx + 220)):
        line = lines[idx]
        collected.append((idx + 1, line))
        opens = line.count("{")
        closes = line.count("}")
        if opens > 0:
            started = True
        brace_depth += opens - closes
        if started and brace_depth <= 0:
            return collected, idx
        if not started and ";" in line and "=>" in line:
            return collected, idx
    return collected, min(len(lines) - 1, start_line_idx + 220)


def scan_materials(assets_dir: Path, root: Path, findings: List[PerfFinding]) -> int:
    count = 0
    for mat_file in assets_dir.rglob("*.mat"):
        if is_skipped_path(mat_file):
            continue
        count += 1
        try:
            text = mat_file.read_text(encoding="utf-8", errors="ignore")
        except OSError:
            continue

        # Skip obvious particle/sprite/UI materials by name heuristic
        lower_name = mat_file.name.lower()
        if any(k in lower_name for k in ("particle", "sprite", "font", "skybox", "ui_")):
            continue

        m = re.search(r"m_EnableInstancingVariants:\s*(\d+)", text)
        if m and m.group(1) == "0":
            rel = str(mat_file.relative_to(root)).replace("\\", "/")
            findings.append(PerfFinding(
                code="MAT001",
                severity="WARN",
                category="GPU Instancing",
                path=rel,
                line=1,
                message=f"Material '{mat_file.name}' has GPU Instancing OFF (m_EnableInstancingVariants: 0). Enable it or run GameCore Hub -> Performance Auditor Auto-Fix.",
            ))
    return count


def scan_prefabs(assets_dir: Path, root: Path, findings: List[PerfFinding]) -> int:
    count = 0
    for prefab in assets_dir.rglob("*.prefab"):
        if is_skipped_path(prefab):
            continue
        count += 1
        try:
            text = prefab.read_text(encoding="utf-8", errors="ignore")
        except OSError:
            continue

        rel = str(prefab.relative_to(root)).replace("\\", "/")

        # UnityEngine.UI.Outline built-in script GUID: e19747de3f5aca642ab2be37e372fb86
        outline_hits = text.count("e19747de3f5aca642ab2be37e372fb86")
        if outline_hits > 0:
            findings.append(PerfFinding(
                code="UI001",
                severity="WARN",
                category="UI Vertex Bloat",
                path=rel,
                line=1,
                message=f"Prefab '{prefab.name}' has {outline_hits} UI Outline component(s) (5x mesh vertices). Prefer Shadow (2x) or TMP Outline.",
            ))

        # Large UI prefab without nested Canvas (Image guid fe87c0e1cc204ed48ad3b37840f39efc + Text guid 5f7201a12d95ffc409449d95f23cf332)
        ui_graphics = text.count("fe87c0e1cc204ed48ad3b37840f39efc") + text.count("5f7201a12d95ffc409449d95f23cf332")
        nested_canvases = text.count("--- !u!223 &")
        if ui_graphics >= 45 and nested_canvases == 0:
            findings.append(PerfFinding(
                code="UI003",
                severity="INFO",
                category="UI Canvas Isolation",
                path=rel,
                line=1,
                message=f"Prefab '{prefab.name}' has {ui_graphics} UI Graphics with 0 nested Sub-Canvases. Isolate dynamic sub-trees via UIViewBase.IsolateDynamicContainer().",
            ))
    return count


def scan_pool_catalogs(assets_dir: Path, root: Path, findings: List[PerfFinding]) -> int:
    count = 0
    for asset in assets_dir.rglob("*PoolCatalog*.asset"):
        if is_skipped_path(asset):
            continue
        count += 1
        try:
            text = asset.read_text(encoding="utf-8", errors="ignore")
        except OSError:
            continue

        rel = str(asset.relative_to(root)).replace("\\", "/")
        prewarms = [int(x) for x in re.findall(r"PrewarmCount:\s*(\d+)", text)]
        maxsizes = [int(x) for x in re.findall(r"MaxSize:\s*(\d+)", text)]
        groups = re.findall(r"Group:\s*(.+)", text)

        for idx in range(min(len(prewarms), len(maxsizes))):
            if maxsizes[idx] > 0 and maxsizes[idx] < prewarms[idx]:
                gname = groups[idx].strip() if idx < len(groups) else f"Entry#{idx}"
                findings.append(PerfFinding(
                    code="POOL001",
                    severity="CRITICAL",
                    category="Pool Catalog",
                    path=rel,
                    line=1,
                    message=f"PoolCatalog entry '{gname}' has MaxSize ({maxsizes[idx]}) < PrewarmCount ({prewarms[idx]}).",
                ))
    return count


def scan_scripts(assets_dir: Path, root: Path, findings: List[PerfFinding]) -> int:
    count = 0
    for cs in assets_dir.rglob("*.cs"):
        if is_skipped_path(cs):
            continue
        rel = str(cs.relative_to(root)).replace("\\", "/")
        if is_editor_or_test_script(rel):
            continue

        count += 1
        try:
            lines = cs.read_text(encoding="utf-8", errors="ignore").splitlines()
        except OSError:
            continue

        # 1. Check stray MonoBehaviour Update/FixedUpdate/LateUpdate
        is_mono = any(": MonoBehaviour" in ln or ", MonoBehaviour" in ln for ln in lines[:80])
        for idx, line in enumerate(lines):
            stripped = line.strip()
            if stripped.startswith("//") or stripped.startswith("*"):
                continue

            if is_mono and MONO_UPDATE_RE.search(stripped):
                findings.append(PerfFinding(
                    code="CPU001",
                    severity="WARN",
                    category="Update Loop",
                    path=rel,
                    line=idx + 1,
                    message=f"MonoBehaviour '{cs.stem}' defines Unity '{MONO_UPDATE_RE.search(stripped).group(1)}()'. Prefer ManagedBehaviour / ITickable / UpdateManagerHub.",
                ))

            if AUTOSAVE_LAMBDA_RE.search(stripped):
                findings.append(PerfFinding(
                    code="CPU004",
                    severity="INFO",
                    category="Zero-GC AutoSave",
                    path=rel,
                    line=idx + 1,
                    message="AutoSave.MarkDirty() uses inline lambda closure. Prefer RegisterSource() once + 0-GC MarkDirty(key).",
                ))

            # 2. Inspect per-frame Tick/Update bodies
            if TICK_METHOD_RE.search(stripped):
                body, _ = extract_method_body(lines, idx)
                for lineno, bline in body[1:]:
                    bs = bline.strip()
                    if bs.startswith("//"):
                        continue
                    m_lookup = HOT_LOOKUP_RE.search(bs)
                    if m_lookup:
                        # Camera.main fallback when cached cam is null is acceptable if guarded by `if (cam == null)`
                        if m_lookup.group(1) == "Camera.main" and "if (" in bs and "== null" in bs:
                            continue
                        findings.append(PerfFinding(
                            code="CPU002",
                            severity="CRITICAL",
                            category="Hot-Path Lookup",
                            path=rel,
                            line=lineno,
                            message=f"Expensive lookup '{m_lookup.group(1)}' inside per-frame loop. Cache the reference in Awake/Initialize.",
                        ))
                    m_linq = LINQ_RE.search(bs)
                    if m_linq:
                        findings.append(PerfFinding(
                            code="CPU003",
                            severity="WARN",
                            category="Zero-GC LINQ",
                            path=rel,
                            line=lineno,
                            message=f"LINQ '.{m_linq.group(1)}()' inside per-frame loop causes GC allocation. Replace with a plain for-loop.",
                        ))
                    if SIZEDELTA_RE.search(bs):
                        findings.append(PerfFinding(
                            code="UI002",
                            severity="WARN",
                            category="UI Layout Rebuild",
                            path=rel,
                            line=lineno,
                            message="Mutating RectTransform.sizeDelta inside a per-frame loop triggers UGUI Layout/Mesh rebuild. Prefer localScale or 1-Graphic MaskableGraphic mesh.",
                        ))

            # 3. Inspect OnDestroy for GameObject spawns
            if ONDESTROY_RE.search(stripped):
                body, _ = extract_method_body(lines, idx)
                for lineno, bline in body[1:]:
                    bs = bline.strip()
                    if not bs.startswith("//") and NEW_GO_RE.search(bs):
                        findings.append(PerfFinding(
                            code="POOL002",
                            severity="CRITICAL",
                            category="Scene Teardown Leak",
                            path=rel,
                            line=lineno,
                            message="Allocating 'new GameObject(...)' inside OnDestroy() leaks scene objects on PlayMode exit / scene unload.",
                        ))

    return count


def compute_health_score(findings: List[PerfFinding]) -> int:
    score = 100
    for f in findings:
        if f.severity == "CRITICAL":
            score -= 15
        elif f.severity == "WARN":
            score -= 3
        else:
            score -= 1
    return max(0, score)


def format_markdown(root: Path, stats: dict, findings: List[PerfFinding], score: int) -> str:
    crits = sum(1 for f in findings if f.severity == "CRITICAL")
    warns = sum(1 for f in findings if f.severity == "WARN")
    infos = sum(1 for f in findings if f.severity == "INFO")

    out = [
        "# GameCore Static Performance Audit Report",
        "",
        f"- **Project Root:** `{root}`",
        f"- **Health Score:** **{score} / 100**",
        f"- **Scanned:** `{stats['scripts']}` C# scripts · `{stats['materials']}` Materials · `{stats['prefabs']}` Prefabs · `{stats['pool_catalogs']}` PoolCatalogs",
        f"- **Findings:** `{crits}` CRITICAL · `{warns}` WARN · `{infos}` INFO",
        "",
    ]
    if not findings:
        out.append("> **CLEAN!** Zero static performance issues detected.")
        return "\n".join(out) + "\n"

    out.append("| Severity | Code | Category | Location | Finding |")
    out.append("|---|---|---|---|---|")
    for f in findings:
        out.append(f"| **{f.severity}** | `{f.code}` | {f.category} | `{f.path}:{f.line}` | {f.message} |")
    return "\n".join(out) + "\n"


def main():
    parser = argparse.ArgumentParser(description="GameCore Static Performance Auditor")
    parser.add_argument("--root", default=".", help="Unity project root directory")
    parser.add_argument("--check", action="store_true", help="Exit with code 1 if CRITICAL issues are found")
    parser.add_argument("--json", action="store_true", help="Output JSON")
    parser.add_argument("--write", default="", help="Optional path to write Markdown report")
    args = parser.parse_args()

    root = Path(args.root).resolve()
    assets_dir = root / "Assets"
    if not assets_dir.is_dir():
        print(f"[perf-audit] ERROR: Assets folder not found at {assets_dir}", file=sys.stderr)
        sys.exit(2)

    findings: List[PerfFinding] = []
    stats = {
        "materials": scan_materials(assets_dir, root, findings),
        "prefabs": scan_prefabs(assets_dir, root, findings),
        "pool_catalogs": scan_pool_catalogs(assets_dir, root, findings),
        "scripts": scan_scripts(assets_dir, root, findings),
    }

    sev_rank = {"CRITICAL": 0, "WARN": 1, "INFO": 2}
    findings.sort(key=lambda f: (sev_rank.get(f.severity, 3), f.code, f.path, f.line))

    score = compute_health_score(findings)
    crits = sum(1 for f in findings if f.severity == "CRITICAL")
    warns = sum(1 for f in findings if f.severity == "WARN")
    infos = sum(1 for f in findings if f.severity == "INFO")

    if args.write:
        out_path = Path(args.write)
        if not out_path.is_absolute():
            out_path = root / out_path
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(format_markdown(root, stats, findings, score), encoding="utf-8")

    if args.json:
        payload = {
            "score": score,
            "stats": stats,
            "summary": {"critical": crits, "warn": warns, "info": infos},
            "findings": [asdict(f) for f in findings],
        }
        print(json.dumps(payload, indent=2))
    else:
        status = "PASS" if crits == 0 else "FAIL"
        print(
            f"[perf-audit] {status} | Score={score}/100 | "
            f"Scripts={stats['scripts']} Mats={stats['materials']} Prefabs={stats['prefabs']} Pools={stats['pool_catalogs']} | "
            f"Crit={crits} Warn={warns} Info={infos}"
        )
        for f in findings:
            print(f"  [{f.severity}] {f.code} ({f.category}) {f.path}:{f.line} - {f.message}")

    if args.check and crits > 0:
        sys.exit(1)


if __name__ == "__main__":
    main()
