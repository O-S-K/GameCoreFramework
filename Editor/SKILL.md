---
name: gamecore-editor
description: How to use and extend the GameCore Hub editor (GameCore > Dashboard, Ctrl+Alt+G) — module tools (Setup, Storage, Audio, Pools, UI Views, Events), [GameCoreSettings] pages for a game's ScriptableObject settings, and custom tabs via IGameCoreDashboardTab / IGameCoreFillTab / IGameCoreDashboardTabProvider.
---

# GameCore Editor (Hub) Skill

## Where things are
- Window: `GameCore > Dashboard (Hub)` (Ctrl+Alt+G). Each module tool also opens as its own dockable window:
  `GameCore > <Module> > ... (Window)`.
- Code: `Editor/Dashboard/` (Hub, `GameCoreEditorUI`, `GameCoreToolWindow`), `Editor/Dashboard/Tabs/` (one file per tool),
  `Editor/Dashboard/Settings/` (settings pages), GUI-free helpers in `Editor/Storage/`, `Editor/Audio/`, `Editor/UI/`.

| Tool (tab id) | Use it for |
|---|---|
| Setup & Generators (`core.setup`) | Scene checklist with one-click fixes, create + assign catalogs, generate bootstrapper / save data / service, install companion packages |
| Storage (`core.storage`) | See where saves live, read/edit saves (auto decrypt + decompress), restore `.bak`, delete saves and PlayerPrefs |
| Audio (`core.audio`) | Edit every `AudioLibrarySO`, preview clips, bulk add, mixer binding, live mixer, generate `SoundId` constants |
| Audio Editor (`core.audio.editor`) | Waveform editor for the clips of one entry: trim, fades, delay, pan, pitch, effects, automation, clip play mode, save as new .wav |
| Pools (`core.pool`) | Live pool stats + prewarm suggestions, edit `PoolCatalogSO` |
| UI Views (`core.ui`) | `UICatalogSO` manager, live open/close, Create View (View + Presenter + Model + prefab) |
| Events (`core.events`) | Publish monitor, subscriber tree, test publisher, generate event structs |

## A game's settings / data assets: use `[GameCoreSettings]`, do NOT add tabs to GameCore
Game-specific settings stay in the game. Mark the ScriptableObject and the Hub builds the page:

```csharp
using GameCore;
using UnityEngine;

[GameCoreSettings("Game/Quest", Order = 10,
    DefaultAssetPath = "Assets/_Game/Data/Quest/QuestCardSettings.asset",
    Description = "Texts and hints of the quest card.")]
public sealed class QuestCardSettings : ScriptableObject
{
    public string ClaimLabelKey = "Quest/quest_claim_btn";
    [Range(0f, 5f)] public float RingSeconds = 1.8f;
}
```

Rules:
- The class MUST live in a `.cs` file with the same name (Unity cannot save the asset otherwise). Concrete classes only.
- Same path = same page. `"Game/Quest"` -> group GAME, page "Quest". First segment picks the group:
  `Game`, `Core`, `Production`, `Security`, `Debug`, `UI`, `Package(s)`. A one-segment path (`"Quest"`) goes to GAME for
  types under `Assets/` and PACKAGES for types in a package.
- Each asset becomes a card with its normal inspector embedded (custom editors and attributes like `[Header]`, `[Range]`
  work). Several assets of one type -> one card each. No asset -> a "Create" card (uses `DefaultAssetPath`).
- `Order` sorts cards on a page and pages in a group. `Title` overrides the card title (default: type name without
  `Settings` / `Config` / `SO`). The attribute is metadata only: zero runtime cost.
- Use `DataTableSO` (skill `gamecore-data-table`) for row/column data from CSV / Google Sheets; use `[GameCoreSettings]`
  for hand-edited settings objects.

## Custom tools (packages or a game that needs more than a settings page)
- Implement `IGameCoreDashboardTab` with a public parameterless constructor; the Hub discovers it via `TypeCache`.
  Set `Category` (`GameCoreDashboardCategory`), a unique `Id`, `Order`, `BadgeText` ("" / count / "WARN n").
- Add `IGameCoreFillTab` when the tab lays out its own toolbar + body + status bar: the Hub then does not wrap it in a
  scroll view, so inner lists get a real height. Read `GameCoreEditorUI.PaneWidth` for the width
  (never `EditorGUIUtility.currentViewWidth`; the Hub has a sidebar).
- Tabs that need constructor arguments (one per asset, per page...) come from an `IGameCoreDashboardTabProvider`
  (parameterless class whose `CreateTabs()` returns them). `GameCoreSettingsTabProvider` is the reference.
- Own window: `GameCoreToolWindow.Open<MyTab>("Title", new Vector2(760, 480))` from a `[MenuItem]`.
- Building blocks in `GameCoreEditorUI`: `BeginToolbar/EndToolbar`, `SearchField`, `BeginSplit/SplitDivider/EndSplit`
  with a `SplitState`, `HeaderRow` + `SortHeader`, `Row` (selectable rows), `PlainRow` (rows that contain buttons or
  fields), `TakeLeft/TakeRight` to slice a row, `Pill`, `Bar`, `StatusBar`, `EmptyStateFill`.

## IMGUI pitfalls already hit in this codebase (do not repeat)
- `EditorGUILayout.BeginScrollView(pos, false, true, ...)` lets rows run under the scrollbar: use `BeginScrollView(pos, ...)`.
- A scroll view with only `MaxHeight` collapses to one row inside a parent scroll view: use `ExpandHeight(true)` in a fill tab.
- `GameCoreEditorUI.Row` consumes mouse-down: rows with inline buttons/fields must use `PlainRow`.
- Table cells: draw with `GUI.Label(rect, text, GameCoreEditorUI.RowLabel)` (clipped), never word-wrapped labels.
- Never change which controls are drawn in the middle of an event (switching tab, mutating the list being drawn):
  defer to the next Layout pass, `EditorApplication.delayCall`, or `GUIUtility.ExitGUI()`.
- Destructive actions ask `EditorUtility.DisplayDialog` first; asset edits use `Undo.RecordObject` + `EditorUtility.SetDirty`.

## Verifying editor work
- Keep GUI-free logic in `public static` methods and unit-test it (`Tests/EditMode/EditorToolLogicTests.cs`,
  `SettingsPagesTests.cs`).
- Tabs are drawn for real by `EveryModuleTab_DrawsInsideARealGuiPass` — but only when tests run WITH a graphics device
  (no `-nographics`); under `-nographics` those tests are skipped, not passed.
- Before reporting UI work as done, look at it in a running Editor (screenshot), at a narrow (~900 px) and a wide window.
