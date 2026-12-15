---
name: demo-match-puzzle
description: Reference implementation of a Match-3 Saga Puzzle game built on GameCoreFramework demonstrating pure-C# PuzzleBoardEngine, async Cascade FSM, VirtualScrollView 100-level Grid bound to ReactiveList, MVP Presenters, and multi-format Storage (Encrypted JSON + PlayerPrefs + XML export).
---

# Demo 3: Match-3 Puzzle (Saga 100 Levels)

## Quick run (0 prefab setup)
1. Import the `Demo 3 - Match-3 Puzzle` sample from Package Manager.
2. Create an empty scene → create an empty GameObject → attach `PuzzleDemoBootstrapper`.
3. Press **Play**:
   - Click two adjacent tiles in turn to swap them and form a row/column of 3+ tiles with the same color/number (automatic Cascade Combo!).
   - Press **100 LEVELS (VirtualScrollView)** to scroll smoothly through the 100-level selection grid (only ~20 buttons are created in the viewport).
   - Press **EXPORT LEVEL (XML)** to export the current level's configuration to an XML file with `StorageFormat.Xml`.

## Core features put to full use
- **Pure C# `PuzzleBoardEngine`**: 100% decoupled from Unity — it can run thousands of simulated games for level balancing in EditMode tests.
- **`AsyncStateMachine`**: `PuzzleInputState` → `PuzzleResolveState` (async cascade combos + audio pitch that rises with the combo chain) → `PuzzleEndState`.
- **`VirtualScrollView` (4-column Grid) + `ReactiveList<LevelEntryModel>`**: shows 100 Saga levels at a smooth 60 FPS without a `LayoutGroup`.
- **MVP UI (`PuzzleBoardPresenter`, `PuzzleLevelSelectPresenter`, `PuzzleResultPopupPresenter`)** + **Priority Popup Queue**.
- **Multi-Format & Multi-Location `IStorageService`**: level progress is saved as Encrypted+Compressed JSON (`StorageOptions.Secure("Puzzle_Slot1")`) through `IAutoSaveService`; audio settings are saved to `PlayerPrefs`; level export uses `StorageFormat.Xml` + `StorageLocation.CustomPath`.
