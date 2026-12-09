#!/usr/bin/env node
/**
 * GameCore Non-Blocking Skill Router Hook (UserPromptSubmit & PreToolUse).
 * Matches user prompt or file path against the 6 GameCore skills and emits a one-time hint per session.
 * Never blocks tool execution (always exits 0).
 */

import fs from "node:fs";
import os from "node:os";
import path from "node:path";

const RULES = [
  {
    skill: "gamecore-ui-screen",
    reason: "UI screen, popup, prefab, CanvasScaler, or Figma workflow detected",
    promptPattern: /\b(popup|screen|hud|ui\b|figma|prefab|canvas|scrollview|button|animator)\b/i,
    filePattern: /(UI|Popup|View|Presenter|HUD|\.prefab$)/i,
  },
  {
    skill: "gamecore-data-table",
    reason: "Data table, CSV, Google Sheet, SheetGuard, or balance config detected",
    promptPattern: /\b(csv|google\s*sheet|sheetguard|datatable|balance|config\s*table|bake\s*data|a\/b\s*variant)\b/i,
    filePattern: /(DataTable|TableSO|\.csv$|SheetGuard)/i,
  },
  {
    skill: "gamecore-fix-bugs",
    reason: "Bug fixing or root-cause triage detected",
    promptPattern: /\b(fix\s*bug|bug|crash|exception|nullreference|broken|issue\s*#|not\s*working|lỗi|sửa\s*lỗi)\b/i,
    filePattern: null,
  },
  {
    skill: "gamecore-release-check",
    reason: "Release build, APK/AAB, Obfuz, or store submission detected",
    promptPattern: /\b(release|build\s*apk|build\s*aab|obfuz|prod\s*profile|store\s*upload|encrypt\s*bundle)\b/i,
    filePattern: /(BuildProfile|SecurityConfig|Obfuz)/i,
  },
  {
    skill: "gamecore-code-review",
    reason: "Code review or pre-done audit requested",
    promptPattern: /\b(code\s*review|review\s*code|audit|check\s*architecture|depgraph)\b/i,
    filePattern: /\.asmdef$/i,
  },
  {
    skill: "gamecore-feature-workflow",
    reason: "New feature design or multi-step implementation detected",
    promptPattern: /\b(new\s*feature|implement\s*system|design\s*spec|create\s*module|tính\s*năng\s*mới|lên\s*plan)\b/i,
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

  const promptText = String(input.prompt || input.user_prompt || "");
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
