#!/usr/bin/env python3
"""
GameCore Static Performance Auditor (perf-audit.py)
Zero-dependency CLI scanner for Unity + GameCore projects.

Checks:
  - MAT001 [WARN]     Material has GPU Instancing OFF (Built-in RP only; skipped on URP/HDRP where the SRP Batcher applies)
  - UI001  [WARN]     Prefab uses UnityEngine.UI.Outline (5x mesh vertices vs 2x Shadow)
  - UI002  [WARN]     RectTransform.sizeDelta mutated inside a per-frame loop
  - UI003  [INFO]     Large UI Prefab (>=45 Graphics, incl. TextMeshPro/RawImage) with no nested Sub-Canvas
  - CPU001 [WARN]     Stray MonoBehaviour Update/FixedUpdate/LateUpdate (direct or inherited base) outside Kernel/Debug/Editor/Tests
  - CPU002 [CRITICAL] GetComponent / FindObjectOfType / GameObject.Find / Camera.main directly inside Tick/Update
           [WARN]     ... the same lookup inside a helper method reached from Tick/Update (verify it runs every frame)
  - CPU003 [WARN]     LINQ calls inside a per-frame loop (only in files that import System.Linq)
  - CPU004 [INFO]     Inline lambda in AutoSave.MarkDirty (prefer RegisterSource + 0-GC MarkDirty(key))
  - POOL001 [CRITICAL] PoolCatalogSO entry with MaxSize > 0 and MaxSize < PrewarmCount
  - POOL002 [CRITICAL] new GameObject(...) allocated inside OnDestroy()

Per-frame loops are Update/LateUpdate/FixedUpdate/Tick/LateTick/FixedTick/UnscaledTick plus every method of the
same class (partial classes included) that they call, up to 4 calls deep.

Health score: starts at 100; CRITICAL -15, WARN -3, INFO -1 per finding, but one rule can cost at most
45 / 15 / 5 points, so a single noisy rule cannot zero the score on its own.

Usage:
  python tools/perf-audit.py --root .
  python tools/perf-audit.py --root . --check             # Exit 1 if any CRITICAL issue, 2 if nothing was scanned
  python tools/perf-audit.py --root . --json
  python tools/perf-audit.py --root . --write Docs/PERF_AUDIT.md
  python tools/perf-audit.py --root . --include-packages  # also scan embedded packages under Packages/
  python tools/perf-audit.py --root . --instancing-on-srp # report MAT001 on URP/HDRP too
"""

import argparse
import json
import os
import re
import sys
from dataclasses import dataclass, asdict
from pathlib import Path
from typing import Dict, Iterator, List, Optional, Set, Tuple

SKIP_DIRS = {"Library", "Temp", "Obj", "obj", "Builds", "Logs", ".git", "UserSettings", "PackageCache", "External"}

TICK_NAMES = {"Update", "LateUpdate", "FixedUpdate", "Tick", "LateTick", "FixedTick", "UnscaledTick"}
MAX_CALL_DEPTH = 4
MAX_BODY_LINES = 800

# Built-in shaders that never benefit from GPU instancing (guid 0000000000000000f000000000000000).
BUILTIN_SHADER_GUID = "0000000000000000f000000000000000"
BUILTIN_NON_INSTANCED_SHADER_IDS = {"10753", "10770"}  # Sprites/Default, UI/Default
MATERIAL_NAME_SKIP = ("particle", "sprite", "font", "skybox", "ui_")

# UGUI / TextMeshPro script GUIDs (stable across Unity versions).
GUID_OUTLINE = "e19747de3f5aca642ab2be37e372fb86"
UI_GRAPHIC_GUIDS = (
    "fe87c0e1cc204ed48ad3b37840f39efc",  # Image
    "5f7201a12d95ffc409449d95f23cf332",  # Text
    "1344c3c82d62a2a41a3576d8abb8e3ea",  # RawImage
    "f4688fdb7df04437aeb418b961361dc5",  # TextMeshProUGUI
)

# Base types that are MonoBehaviours without being declared inside the scanned folders.
KNOWN_MONO_BASES = {
    "MonoBehaviour", "UIBehaviour", "Graphic", "MaskableGraphic", "Selectable", "NetworkBehaviour",
    "AppBootstrapper", "SceneScopeBootstrapper", "MonoModuleInstaller", "ManagedBehaviour", "JobTransformBehaviour",
    "PooledEntityBase", "UIRoot", "UIViewBase", "VirtualScrollView",
}

CS_KEYWORDS = {
    "if", "else", "while", "for", "foreach", "switch", "return", "using", "lock", "catch", "new", "await", "throw",
    "yield", "in", "is", "as", "case", "typeof", "nameof", "sizeof", "default", "do", "try", "finally", "fixed",
    "checked", "unchecked", "when", "where", "get", "set", "base", "this", "delegate", "stackalloc",
}

METHOD_DECL_RE = re.compile(
    r"^\s*(?:\[[^\]]*\]\s*)*"
    r"(?:(?:public|private|protected|internal|static|override|virtual|sealed|async|unsafe|new|extern|partial|readonly)\s+)*"
    r"(?P<ret>[\w\.<>\[\],\?]+)\s+(?P<name>\w+)\s*(?:<[^>()]*>)?\s*\((?P<params>[^()]*)\)\s*"
    r"(?:where\b[^{=;]*)?(?P<open>\{|=>|$)"
)
CLASS_DECL_RE = re.compile(r"\b(?P<partial>partial\s+)?class\s+(?P<name>\w+)\s*(?:<[^>]*>)?\s*(?::\s*(?P<base>[\w\.]+))?")
CALL_RE = re.compile(r"(?<![\.\w])(?:this\s*\.\s*)?(\w+)\s*\(")
HOT_LOOKUP_RE = re.compile(
    r"(?<!\w)(GetComponent|GetComponents|GetComponentInChildren|GetComponentsInChildren|GetComponentInParent|"
    r"FindObjectOfType|FindObjectsOfType|FindFirstObjectByType|FindAnyObjectByType|FindObjectsByType|"
    r"GameObject\.Find|GameObject\.FindWithTag|GameObject\.FindGameObjectWithTag|GameObject\.FindGameObjectsWithTag|"
    r"Camera\.main)\b"
)
LINQ_RE = re.compile(r"\.(Where|Select|SelectMany|ToList|ToArray|ToDictionary|OrderBy|OrderByDescending|GroupBy|First|FirstOrDefault|Last|LastOrDefault|Any|All|Count|Sum|Distinct)\s*\(")
LINQ_NEEDS_ARGUMENT = {"Where", "Select", "SelectMany", "OrderBy", "OrderByDescending", "GroupBy", "ToDictionary", "All"}
SIZEDELTA_RE = re.compile(r"\.sizeDelta\s*=(?!=)")
AUTOSAVE_LAMBDA_RE = re.compile(r"\.MarkDirty\s*\([^;\n]*=>")
NEW_GO_RE = re.compile(r"\bnew\s+GameObject\s*\(")
NULL_GUARD_RE = re.compile(r"==\s*null|\bis\s+null\b|\?\?=|!\s*\w+\s*\)")


@dataclass
class PerfFinding:
    code: str
    severity: str  # CRITICAL | WARN | INFO
    category: str
    path: str
    line: int
    message: str


@dataclass
class Method:
    name: str
    path: str
    decl_line: int
    body: List[Tuple[int, str]]  # (1-based line number, sanitized text); the first item is the rest of the declaration line


@dataclass
class ScriptFile:
    rel: str
    stem: str
    raw: List[str]
    clean: List[str]
    uses_linq: bool
    classes: List[Tuple[str, Optional[str], bool]]  # (name, base, is_partial)
    methods: List[Method]


# ---------------------------------------------------------------------------------------------------------------------
# File walking
# ---------------------------------------------------------------------------------------------------------------------

def iter_files(base: Path, suffixes: Tuple[str, ...]) -> Iterator[Path]:
    """Walks `base`, pruning Unity-generated folders by their name RELATIVE to the scan root.

    Only folders below `base` are tested, so a project that itself lives under a folder called Temp/Builds/Library
    is still scanned (the old absolute-path test silently skipped everything and reported a clean PASS).
    """
    for dirpath, dirnames, filenames in os.walk(base):
        dirnames[:] = [d for d in dirnames if d not in SKIP_DIRS and not d.endswith("~") and not d.startswith(".")]
        for fn in filenames:
            if fn.endswith(suffixes):
                yield Path(dirpath) / fn


def rel_posix(p: Path, root: Path) -> str:
    return str(p.relative_to(root)).replace("\\", "/")


def read_text(p: Path) -> Optional[str]:
    try:
        return p.read_text(encoding="utf-8", errors="ignore")
    except OSError:
        return None


def is_editor_or_test_script(rel_path: str) -> bool:
    norm = "/" + rel_path.replace("\\", "/")
    return any(seg in norm for seg in ("/Editor/", "/Tests/", "/PlayModeTests/", "/EditModeTests/", "/Benchmarks/"))


def is_kernel_or_debug_script(rel_path: str) -> bool:
    norm = "/" + rel_path.replace("\\", "/")
    return "/Kernel/" in norm or "/Debug/" in norm


# ---------------------------------------------------------------------------------------------------------------------
# C# light parsing
# ---------------------------------------------------------------------------------------------------------------------

def sanitize(lines: List[str]) -> List[str]:
    """Blanks string/char literals and comments so braces and identifiers inside them are never counted."""
    out: List[str] = []
    in_block = False
    in_verbatim = False
    for line in lines:
        buf = []
        i, n = 0, len(line)
        while i < n:
            ch = line[i]
            nxt = line[i + 1] if i + 1 < n else ""
            if in_block:
                if ch == "*" and nxt == "/":
                    in_block = False
                    i += 2
                else:
                    i += 1
                continue
            if in_verbatim:
                if ch == '"' and nxt == '"':
                    i += 2
                elif ch == '"':
                    in_verbatim = False
                    buf.append('"')
                    i += 1
                else:
                    i += 1
                continue
            if ch == "/" and nxt == "/":
                break
            if ch == "/" and nxt == "*":
                in_block = True
                i += 2
                continue
            if ch in "@$" and (nxt == '"' or (nxt in "@$" and nxt != ch and line[i + 2:i + 3] == '"')):
                prefix = line[i:i + (1 if nxt == '"' else 2)]
                i += len(prefix) + 1
                if "@" in prefix:
                    in_verbatim = True
                    buf.append('"')
                    continue
                buf.append('""')  # $"..." interpolated string: skip like a normal literal
                while i < n:
                    if line[i] == "\\":
                        i += 2
                        continue
                    if line[i] == '"':
                        i += 1
                        break
                    i += 1
                continue
            if ch == '"':
                buf.append('""')
                i += 1
                while i < n:
                    if line[i] == "\\":
                        i += 2
                        continue
                    if line[i] == '"':
                        i += 1
                        break
                    i += 1
                continue
            if ch == "'":
                j = i + 1
                if j < n and line[j] == "\\":
                    j += 1
                j += 1
                if j < n and line[j] == "'":
                    buf.append("' '")
                    i = j + 1
                    continue
            buf.append(ch)
            i += 1
        out.append("".join(buf))
    return out


def extract_body(clean: List[str], start_idx: int, start_col: int, opener: str) -> List[Tuple[int, str]]:
    """Returns the method body as (line number, text) pieces, starting right after the parameter list."""
    pieces: List[Tuple[int, str]] = []
    depth = 0
    started = opener == "{"
    expression_bodied = opener == "=>"
    if started:
        depth = 1
    last = min(len(clean), start_idx + MAX_BODY_LINES)
    for idx in range(start_idx, last):
        text = clean[idx][start_col:] if idx == start_idx else clean[idx]
        if not started and not expression_bodied:
            # The opening token is on a following line: `{` or `=>`.
            stripped = text.strip()
            if not stripped:
                continue
            if stripped.startswith("=>"):
                expression_bodied = True
                text = text.replace("=>", "  ", 1)
            elif stripped.startswith("{"):
                started = True
                depth = 1
                text = text.replace("{", " ", 1)
            else:
                return pieces  # not a method body after all
        if expression_bodied:
            cut = None
            for pos, ch in enumerate(text):
                if ch in "({[":
                    depth += 1
                elif ch in ")}]":
                    depth -= 1
                elif ch == ";" and depth <= 0:
                    cut = pos
                    break
            if cut is not None:
                pieces.append((idx + 1, text[:cut]))
                return pieces
            pieces.append((idx + 1, text))
            continue
        end_pos = None
        for pos, ch in enumerate(text):
            if ch == "{":
                depth += 1
            elif ch == "}":
                depth -= 1
                if depth <= 0:
                    end_pos = pos
                    break
        if end_pos is not None:
            pieces.append((idx + 1, text[:end_pos]))
            return pieces
        pieces.append((idx + 1, text))
    return pieces


def parse_script(cs: Path, root: Path) -> Optional[ScriptFile]:
    text = read_text(cs)
    if text is None:
        return None
    raw = text.splitlines()
    clean = sanitize(raw)
    classes: List[Tuple[str, Optional[str], bool]] = []
    methods: List[Method] = []
    rel = rel_posix(cs, root)
    for idx, line in enumerate(clean):
        if "class" in line:
            for m in CLASS_DECL_RE.finditer(line):
                base = m.group("base")
                classes.append((m.group("name"), base.split(".")[-1] if base else None, bool(m.group("partial"))))
        if "(" not in line:
            continue
        m = METHOD_DECL_RE.match(line)
        if not m or m.group("name") in CS_KEYWORDS or m.group("ret") in CS_KEYWORDS:
            continue
        opener = m.group("open")
        body = extract_body(clean, idx, m.end(), opener)
        if not body:
            continue
        methods.append(Method(name=m.group("name"), path=rel, decl_line=idx + 1, body=body))
    return ScriptFile(
        rel=rel, stem=cs.stem, raw=raw, clean=clean,
        uses_linq=any(re.match(r"\s*using\s+System\.Linq\s*;", ln) for ln in raw[:80]),
        classes=classes, methods=methods,
    )


def build_mono_resolver(files: List[ScriptFile]):
    bases: Dict[str, Optional[str]] = {}
    for f in files:
        for name, base, _ in f.classes:
            if base or name not in bases:
                bases[name] = base

    cache: Dict[str, bool] = {}

    def is_mono(name: Optional[str], depth: int = 0) -> bool:
        if not name:
            return False
        if name in KNOWN_MONO_BASES:
            return True
        if name in cache:
            return cache[name]
        if depth > 12:
            return False
        cache[name] = False  # cycle guard
        result = is_mono(bases.get(name), depth + 1)
        cache[name] = result
        return result

    return is_mono


# ---------------------------------------------------------------------------------------------------------------------
# Scanners
# ---------------------------------------------------------------------------------------------------------------------

def detect_render_pipeline(root: Path) -> str:
    """Returns 'SRP' when a Scriptable Render Pipeline asset is assigned (URP/HDRP), otherwise 'Built-in'."""
    for name, key in (("GraphicsSettings.asset", "m_CustomRenderPipeline"), ("QualitySettings.asset", "customRenderPipeline")):
        text = read_text(root / "ProjectSettings" / name)
        if not text:
            continue
        for m in re.finditer(key + r":\s*\{fileID:\s*(-?\d+)", text):
            if m.group(1) != "0":
                return "SRP"
    return "Built-in"


def scan_materials(bases: List[Path], root: Path, findings: List[PerfFinding], report_instancing: bool) -> int:
    count = 0
    for base in bases:
        for mat_file in iter_files(base, (".mat",)):
            count += 1
            if not report_instancing:
                continue
            if any(k in mat_file.name.lower() for k in MATERIAL_NAME_SKIP):
                continue
            text = read_text(mat_file)
            if text is None:
                continue
            shader = re.search(r"m_Shader:\s*\{fileID:\s*(-?\d+)(?:,\s*guid:\s*([0-9a-f]+))?", text)
            if shader and shader.group(2) == BUILTIN_SHADER_GUID and shader.group(1) in BUILTIN_NON_INSTANCED_SHADER_IDS:
                continue
            m = re.search(r"m_EnableInstancingVariants:\s*(\d+)", text)
            if m and m.group(1) == "0":
                findings.append(PerfFinding(
                    code="MAT001", severity="WARN", category="GPU Instancing", path=rel_posix(mat_file, root), line=1,
                    message=f"Material '{mat_file.name}' has GPU Instancing OFF (m_EnableInstancingVariants: 0). Enable it or run GameCore Hub -> Performance Auditor Auto-Fix.",
                ))
    return count


def scan_prefabs(bases: List[Path], root: Path, findings: List[PerfFinding]) -> int:
    count = 0
    for base in bases:
        for prefab in iter_files(base, (".prefab",)):
            count += 1
            text = read_text(prefab)
            if text is None:
                continue
            rel = rel_posix(prefab, root)

            outline_hits = text.count(GUID_OUTLINE)
            if outline_hits > 0:
                findings.append(PerfFinding(
                    code="UI001", severity="WARN", category="UI Vertex Bloat", path=rel, line=1,
                    message=f"Prefab '{prefab.name}' has {outline_hits} UI Outline component(s) (5x mesh vertices). Prefer Shadow (2x) or TMP Outline.",
                ))

            ui_graphics = sum(text.count(g) for g in UI_GRAPHIC_GUIDS)
            canvases = text.count("--- !u!223 &")
            # One Canvas is the prefab's own root canvas (or its single host); a Sub-Canvas needs at least a second one.
            if ui_graphics >= 45 and canvases <= 1:
                findings.append(PerfFinding(
                    code="UI003", severity="INFO", category="UI Canvas Isolation", path=rel, line=1,
                    message=f"Prefab '{prefab.name}' has {ui_graphics} UI Graphics and {canvases} Canvas (no nested Sub-Canvas). Isolate dynamic sub-trees via UIViewBase.IsolateDynamicContainer().",
                ))
    return count


def scan_pool_catalogs(bases: List[Path], root: Path, findings: List[PerfFinding]) -> int:
    count = 0
    for base in bases:
        for asset in iter_files(base, (".asset",)):
            if "PoolCatalog" not in asset.name:
                continue
            count += 1
            text = read_text(asset)
            if text is None:
                continue
            rel = rel_posix(asset, root)
            # Each YAML list item ("  - Group: ...") is one catalog entry: read its fields together, never by index.
            entry_lines: List[Tuple[int, List[str]]] = []
            for lineno, line in enumerate(text.splitlines(), start=1):
                if re.match(r"\s*-\s+\w+:", line):
                    entry_lines.append((lineno, [line]))
                elif entry_lines:
                    entry_lines[-1][1].append(line)
            for idx, (lineno, lines) in enumerate(entry_lines):
                chunk = "\n".join(lines)
                pre = re.search(r"\bPrewarmCount:\s*(\d+)", chunk)
                mx = re.search(r"\bMaxSize:\s*(\d+)", chunk)
                if not pre or not mx:
                    continue
                prewarm, maxsize = int(pre.group(1)), int(mx.group(1))
                if 0 < maxsize < prewarm:
                    grp = re.search(r"\bGroup:\s*(.+)", chunk)
                    gname = grp.group(1).strip() if grp else f"Entry#{idx}"
                    findings.append(PerfFinding(
                        code="POOL001", severity="CRITICAL", category="Pool Catalog", path=rel, line=lineno,
                        message=f"PoolCatalog entry '{gname}' has MaxSize ({maxsize}) < PrewarmCount ({prewarm}).",
                    ))
    return count


def is_null_guarded(body: List[Tuple[int, str]], pos: int) -> bool:
    """True for the lazy-cache idiom: `if (x == null) x = Lookup();` / `x ??= Lookup();` on this or the previous statement."""
    text = body[pos][1]
    if NULL_GUARD_RE.search(text):
        return True
    for back in range(pos - 1, max(-1, pos - 3), -1):
        prev = body[back][1].strip()
        if not prev or prev == "{":
            continue
        return "if" in prev and NULL_GUARD_RE.search(prev) is not None
    return False


def scan_hot_body(f: ScriptFile, method: Method, via: Optional[str], findings: List[PerfFinding], seen: Set[Tuple[str, int, str]]) -> None:
    indirect = via is not None
    suffix = f" Reached from {via}; confirm it runs every frame." if indirect else ""

    def add(code: str, severity: str, category: str, lineno: int, message: str) -> None:
        key = (method.path, lineno, code)
        if key in seen:
            return
        seen.add(key)
        findings.append(PerfFinding(code=code, severity=severity, category=category, path=method.path, line=lineno, message=message + suffix))

    for pos, (lineno, text) in enumerate(method.body):
        if not text.strip():
            continue
        m_lookup = HOT_LOOKUP_RE.search(text)
        if m_lookup and not is_null_guarded(method.body, pos):
            add("CPU002", "WARN" if indirect else "CRITICAL", "Hot-Path Lookup", lineno,
                f"Expensive lookup '{m_lookup.group(1)}' inside per-frame loop. Cache the reference in Awake/Initialize.")
        if f.uses_linq:
            m_linq = LINQ_RE.search(text)
            # `.Select()` / `.Where()` with no argument cannot be LINQ (e.g. Selectable.Select()).
            if m_linq and not (m_linq.group(1) in LINQ_NEEDS_ARGUMENT and text[m_linq.end():].lstrip().startswith(")")):
                add("CPU003", "WARN", "Zero-GC LINQ", lineno,
                    f"LINQ '.{m_linq.group(1)}()' inside per-frame loop causes GC allocation. Replace with a plain for-loop.")
        if SIZEDELTA_RE.search(text):
            add("UI002", "WARN", "UI Layout Rebuild", lineno,
                "Mutating RectTransform.sizeDelta inside a per-frame loop triggers UGUI Layout/Mesh rebuild. Prefer localScale or 1-Graphic MaskableGraphic mesh.")


def scan_scripts(bases: List[Path], root: Path, findings: List[PerfFinding]) -> int:
    files: List[ScriptFile] = []
    for base in bases:
        for cs in iter_files(base, (".cs",)):
            if is_editor_or_test_script(rel_posix(cs, root)):
                continue
            parsed = parse_script(cs, root)
            if parsed is not None:
                files.append(parsed)

    is_mono = build_mono_resolver(files)

    # Methods are grouped per class so helpers living in another file of a partial class are followed too.
    groups: Dict[str, List[Tuple[ScriptFile, Method]]] = {}
    for f in files:
        partial = next((name for name, _, is_partial in f.classes if is_partial), None)
        key = "class:" + partial if partial else "file:" + f.rel
        groups.setdefault(key, []).extend((f, m) for m in f.methods)

    seen: Set[Tuple[str, int, str]] = set()

    for f in files:
        mono_class = next((name for name, base, _ in f.classes if is_mono(base)), None)
        skip_update_rule = is_kernel_or_debug_script(f.rel)

        for m in f.methods:
            if mono_class and not skip_update_rule and m.name in ("Update", "LateUpdate", "FixedUpdate"):
                decl = f.clean[m.decl_line - 1]
                if re.search(r"\b" + m.name + r"\s*\(\s*\)", decl):
                    findings.append(PerfFinding(
                        code="CPU001", severity="WARN", category="Update Loop", path=f.rel, line=m.decl_line,
                        message=f"MonoBehaviour '{mono_class}' defines Unity '{m.name}()'. Prefer ManagedBehaviour / ITickable / UpdateManagerHub.",
                    ))
            if m.name == "OnDestroy":
                for lineno, text in m.body:
                    if NEW_GO_RE.search(text):
                        findings.append(PerfFinding(
                            code="POOL002", severity="CRITICAL", category="Scene Teardown Leak", path=f.rel, line=lineno,
                            message="Allocating 'new GameObject(...)' inside OnDestroy() leaks scene objects on PlayMode exit / scene unload.",
                        ))

        for idx, line in enumerate(f.clean):
            if AUTOSAVE_LAMBDA_RE.search(line):
                findings.append(PerfFinding(
                    code="CPU004", severity="INFO", category="Zero-GC AutoSave", path=f.rel, line=idx + 1,
                    message="AutoSave.MarkDirty() uses inline lambda closure. Prefer RegisterSource() once + 0-GC MarkDirty(key).",
                ))

    # Per-frame bodies: every tick method, then the same-class methods they call (breadth-first, depth-limited).
    for members in groups.values():
        by_name: Dict[str, List[Tuple[ScriptFile, Method]]] = {}
        for f, m in members:
            by_name.setdefault(m.name, []).append((f, m))
        visited: Set[Tuple[str, int]] = set()
        queue: List[Tuple[ScriptFile, Method, Optional[str], int]] = []
        for f, m in members:
            if m.name in TICK_NAMES:
                queue.append((f, m, None, 0))
                visited.add((m.path, m.decl_line))
        while queue:
            f, m, via, depth = queue.pop(0)
            scan_hot_body(f, m, via, findings, seen)
            if depth >= MAX_CALL_DEPTH:
                continue
            for _, text in m.body:
                for call in CALL_RE.finditer(text):
                    callee = call.group(1)
                    if callee in CS_KEYWORDS or callee in TICK_NAMES or callee not in by_name:
                        continue
                    for cf, cm in by_name[callee]:
                        ident = (cm.path, cm.decl_line)
                        if ident in visited:
                            continue
                        visited.add(ident)
                        root_name = via.split("(")[0] if via else m.name
                        queue.append((cf, cm, f"{root_name}() via {cm.name}()", depth + 1))

    return len(files)


# ---------------------------------------------------------------------------------------------------------------------
# Reporting
# ---------------------------------------------------------------------------------------------------------------------

SEVERITY_COST = {"CRITICAL": (15, 45), "WARN": (3, 15), "INFO": (1, 5)}  # (points per finding, max points per rule)


def compute_health_score(findings: List[PerfFinding]) -> int:
    per_rule: Dict[Tuple[str, str], int] = {}
    for f in findings:
        per_rule[(f.code, f.severity)] = per_rule.get((f.code, f.severity), 0) + 1
    score = 100
    for (_, severity), n in per_rule.items():
        each, cap = SEVERITY_COST.get(severity, (1, 5))
        score -= min(cap, each * n)
    return max(0, score)


def format_markdown(root: Path, stats: dict, findings: List[PerfFinding], score: int, notes: List[str]) -> str:
    crits = sum(1 for f in findings if f.severity == "CRITICAL")
    warns = sum(1 for f in findings if f.severity == "WARN")
    infos = sum(1 for f in findings if f.severity == "INFO")

    out = [
        "# GameCore Static Performance Audit Report",
        "",
        f"- **Project Root:** `{root}`",
        f"- **Render Pipeline:** `{stats['render_pipeline']}`",
        f"- **Health Score:** **{score} / 100**",
        f"- **Scanned:** `{stats['scripts']}` C# scripts · `{stats['materials']}` Materials · `{stats['prefabs']}` Prefabs · `{stats['pool_catalogs']}` PoolCatalogs",
        f"- **Findings:** `{crits}` CRITICAL · `{warns}` WARN · `{infos}` INFO",
    ]
    out.extend(f"- **Note:** {n}" for n in notes)
    out.append("")
    if not findings:
        out.append("> **CLEAN!** Zero static performance issues detected." if stats["total_files"] else "> **NOTHING SCANNED.** No scripts, materials or prefabs were found under the scan folders.")
        return "\n".join(out) + "\n"

    out.append("| Severity | Code | Category | Location | Finding |")
    out.append("|---|---|---|---|---|")
    for f in findings:
        out.append(f"| **{f.severity}** | `{f.code}` | {f.category} | `{f.path}:{f.line}` | {f.message} |")
    return "\n".join(out) + "\n"


def embedded_package_dirs(root: Path) -> List[Path]:
    packages = root / "Packages"
    if not packages.is_dir():
        return []
    return [d for d in sorted(packages.iterdir()) if d.is_dir() and (d / "package.json").is_file()]


def main():
    parser = argparse.ArgumentParser(description="GameCore Static Performance Auditor")
    parser.add_argument("--root", default=".", help="Unity project root directory")
    parser.add_argument("--check", action="store_true", help="Exit 1 if CRITICAL issues are found, 2 if nothing was scanned")
    parser.add_argument("--json", action="store_true", help="Output JSON")
    parser.add_argument("--write", default="", help="Optional path to write Markdown report")
    parser.add_argument("--include-packages", action="store_true", help="Also scan embedded packages under Packages/")
    parser.add_argument("--instancing-on-srp", action="store_true", help="Report MAT001 even when URP/HDRP is active")
    args = parser.parse_args()

    root = Path(args.root).resolve()
    assets_dir = root / "Assets"
    if not assets_dir.is_dir():
        print(f"[perf-audit] ERROR: Assets folder not found at {assets_dir}", file=sys.stderr)
        sys.exit(2)

    bases = [assets_dir] + (embedded_package_dirs(root) if args.include_packages else [])
    pipeline = detect_render_pipeline(root)
    report_instancing = pipeline == "Built-in" or args.instancing_on_srp
    notes: List[str] = []
    if not report_instancing:
        notes.append("MAT001 (GPU Instancing OFF) skipped: a Scriptable Render Pipeline is active and SRP Batcher-compatible shaders do not use instancing. Pass --instancing-on-srp to report it anyway.")

    findings: List[PerfFinding] = []
    stats = {
        "materials": scan_materials(bases, root, findings, report_instancing),
        "prefabs": scan_prefabs(bases, root, findings),
        "pool_catalogs": scan_pool_catalogs(bases, root, findings),
        "scripts": scan_scripts(bases, root, findings),
        "render_pipeline": pipeline,
    }
    stats["total_files"] = stats["materials"] + stats["prefabs"] + stats["pool_catalogs"] + stats["scripts"]
    nothing_scanned = stats["total_files"] == 0
    if nothing_scanned:
        notes.append("Nothing was scanned: no .cs/.mat/.prefab files found under the scan folders. This is NOT a clean result.")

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
        out_path.write_text(format_markdown(root, stats, findings, score, notes), encoding="utf-8")

    if args.json:
        payload = {
            "score": score,
            "stats": stats,
            "summary": {"critical": crits, "warn": warns, "info": infos},
            "notes": notes,
            "findings": [asdict(f) for f in findings],
        }
        print(json.dumps(payload, indent=2))
    else:
        status = "EMPTY" if nothing_scanned else ("PASS" if crits == 0 else "FAIL")
        print(
            f"[perf-audit] {status} | Score={score}/100 | RP={pipeline} | "
            f"Scripts={stats['scripts']} Mats={stats['materials']} Prefabs={stats['prefabs']} Pools={stats['pool_catalogs']} | "
            f"Crit={crits} Warn={warns} Info={infos}"
        )
        for n in notes:
            print(f"  [NOTE] {n}")
        for f in findings:
            print(f"  [{f.severity}] {f.code} ({f.category}) {f.path}:{f.line} - {f.message}")

    if args.check:
        if nothing_scanned:
            sys.exit(2)
        if crits > 0:
            sys.exit(1)


if __name__ == "__main__":
    main()
