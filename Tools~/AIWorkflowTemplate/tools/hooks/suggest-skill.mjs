#!/usr/bin/env node
/**
 * GameCore Non-Blocking Skill Router Hook (UserPromptSubmit / PreToolUse).
 * Supports English, accented Vietnamese, and unaccented Vietnamese via NFD normalization.
 * Matches user prompt or file path against all 8 GameCore skills and emits a one-time hint per session.
 * Never blocks tool execution (always exits 0).
 */

import fs from "node:fs";
import os from "node:os";
import path from "node:path";

function normalizeText(str) {
  return String(str || "")
    .normalize("NFD")
    .replace(/[\u0300-\u036f]/g, "")
    .replace(/đ/g, "d")
    .replace(/Đ/g, "D")
    .toLowerCase();
}

const RULES = [
  {
    skill: "gamecore-perf-audit",
    reason: "Performance profiling, FPS drop, GC allocation, Draw Call, or Canvas rebuild optimization detected",
    promptPattern: /\b(fps|lag|giat|tut\s*fps|hieu\s*nang|toi\s*uu|perf|performance|profiler|draw\s*call|batching|instancing|gc\s*alloc|canvas\s*rebuild|memory\s*leak|chong\s*giat|nang\s*may|(?:bi|chay|load|game|rat|hoi|qua)\s*cham|cham\s*(?:qua|hon|lam|the|vay|di|dan))\b/i,
    filePattern: /(Simulation|ComboFx|Performance|Profiler|SpatialHash|perf-audit)/i,
  },
  {
    skill: "gamecore-ui-screen",
    reason: "UI screen, popup, prefab, CanvasScaler, or Figma workflow detected",
    promptPattern: /\b(popup|screen|hud|ui\b|figma|prefab|canvas|scrollview|button|animator|man hinh|giao dien)\b/i,
    filePattern: /(UI|Popup|View|Presenter|HUD|\.prefab$)/i,
  },
  {
    skill: "gamecore-data-table",
    reason: "Data table, CSV, Google Sheet, SheetGuard, or balance config detected",
    promptPattern: /\b(csv|google\s*sheet|sheetguard|datatable|balance|config\s*table|bake\s*data|a\/b\s*variant|bang\s*du\s*lieu|bang\s*csv|can\s*bang)\b/i,
    filePattern: /(DataTable|TableSO|\.csv$|SheetGuard)/i,
  },
  {
    skill: "gamecore-editor-tools",
    reason: "Editor tooling, Hub dashboard page, or settings ScriptableObject detected",
    promptPattern: /\b(editor\s*tool|editor\s*window|custom\s*editor|dashboard|hub\s*tab|settings\s*page|gamecoresettings|scriptableobject\s*settings|cong\s*cu\s*editor|trang\s*settings|bang\s*settings)\b/i,
    filePattern: /(Editor\/.*Tab\.cs$|DashboardTab|Settings\.cs$)/i,
  },
  {
    skill: "gamecore-fix-bugs",
    reason: "Bug fixing or root-cause triage detected",
    promptPattern: /\b(fix\s*bug|bug|crash|exception|nullreference|broken|issue\s*#|not\s*working|sua\s*loi|bi\s*loi|treo\s*game)\b/i,
    filePattern: null,
  },
  {
    skill: "gamecore-release-check",
    reason: "Release build, APK/AAB, Obfuz, or store submission detected",
    promptPattern: /\b(release|build\s*apk|build\s*aab|obfuz|prod\s*profile|store\s*upload|up\s*store|encrypt\s*bundle|xuat\s*ban)\b/i,
    filePattern: /(BuildProfile|SecurityConfig|Obfuz)/i,
  },
  {
    skill: "gamecore-code-review",
    reason: "Code review or pre-done audit requested",
    promptPattern: /\b(code\s*review|review\s*code|audit|check\s*architecture|depgraph|kiem\s*tra\s*code|kiem\s*tra\s*kien\s*truc)\b/i,
    filePattern: /\.asmdef$/i,
  },
  {
    skill: "gamecore-feature-workflow",
    reason: "New feature design or multi-step implementation detected",
    promptPattern: /\b(new\s*feature|implement\s*system|design\s*spec|create\s*module|tinh\s*nang\s*moi|them\s*tinh\s*nang|lam\s*tinh\s*nang|len\s*plan|len\s*ke\s*hoach)\b/i,
    filePattern: null,
  },
];

function readStdinSync() {
  try {
    return fs.readFileSync(0, "utf8");
  } catch {
    return "";
  }
}

function loadState(stateFile) {
  try {
    return JSON.parse(fs.readFileSync(stateFile, "utf8"));
  } catch {
    return { shown: [] };
  }
}

function saveState(stateFile, state) {
  try {
    fs.writeFileSync(stateFile, JSON.stringify(state), "utf8");
  } catch {
    // Non-fatal
  }
}

function main() {
  const raw = readStdinSync().trim();
  if (!raw) return;

  let input = {};
  try {
    input = JSON.parse(raw);
  } catch {
    input = { prompt: raw };
  }

  const sessionId = String(input.session_id || input.sessionId || "default").replace(/[^a-zA-Z0-9_-]/g, "");
  const stateFile = path.join(os.tmpdir(), `gamecore-suggest-skill-${sessionId}.json`);
  const state = loadState(stateFile);
  const shownSet = new Set(state.shown || []);

  const promptText = normalizeText(input.prompt || input.user_prompt || "");
  const toolInput = input.tool_input || {};
  const targetFile = String(toolInput.file_path || toolInput.path || toolInput.Path || "");

  const matched = [];
  for (const rule of RULES) {
    if (shownSet.has(rule.skill)) continue;
    const hitPrompt = promptText && rule.promptPattern && rule.promptPattern.test(promptText);
    const hitFile = targetFile && rule.filePattern && rule.filePattern.test(targetFile);
    if (hitPrompt || hitFile) {
      matched.push(rule);
      shownSet.add(rule.skill);
    }
  }

  if (matched.length === 0) return;

  state.shown = Array.from(shownSet);
  saveState(stateFile, state);

  const hints = matched
    .map((r) => `- Load skill \`${r.skill}\` (.agents/skills/${r.skill}/SKILL.md) — ${r.reason}.`)
    .join("\n");

  process.stdout.write(`[GameCore Skill Hint]\n${hints}\n`);
}

main();
