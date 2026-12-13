---
name: gamecore-editor-tools
description: Add or change editor tooling in a GameCore project — expose a game's ScriptableObject settings in the GameCore Hub with [GameCoreSettings], or build a custom Hub tab/window — and verify it in the running Editor.
---

# GameCore Editor Tools Workflow

Use this skill when the developer wants settings/config assets editable in one place, a "dashboard" page for a feature,
or a custom editor tool. Full API reference: `Packages/com.gamecore.framework/Editor/SKILL.md`.

## 1. Decide what is needed (ask if unclear)
| Need | Do |
|---|---|
| Hand-edited settings/config objects (texts, tuning values, keys, curves) | `[GameCoreSettings("Game/<Page>")]` on the ScriptableObject — no editor code |
| Row/column data from CSV / Google Sheets | `DataTableSO` + baker (skill `gamecore-data-table`) |
| A tool with its own behaviour (live view, batch actions, generators) | Custom tab: `IGameCoreDashboardTab` + `IGameCoreFillTab` |

Never add game-specific tabs or settings classes inside the GameCore package; they belong to the game's assemblies.

## 2. Settings page (most common)
1. For each settings class, put it in `<ClassName>.cs` (same name, required by Unity) in the feature's runtime assembly.
2. Add the attribute; pick ONE page path per feature and reuse it on every class of that feature:
   ```csharp
   [GameCoreSettings("Game/Quest", Order = 10, DefaultAssetPath = "Assets/_Game/Data/Quest/QuestCardSettings.asset")]
   public sealed class QuestCardSettings : ScriptableObject { ... }
   ```
   Use `Order` to set card order, `Description` for a one-line hint, `Title` only when the type name reads badly.
3. Use `[Header]`, `[Tooltip]`, `[Range]`, `[Min]` on fields: the embedded inspector shows them.
4. Compile (0 errors), open `GameCore > Dashboard (Hub)` (Ctrl+Alt+G) → GAME → the page. Missing assets show a
   "Create" card: create them, or tell the developer where they will be created.
5. If runtime code loads the asset (Resources / Addressables / a catalog reference), make sure `DefaultAssetPath` matches
   that location so "Create" puts it where the game looks.

## 3. Custom tab / window
1. Read `Editor/SKILL.md` ("Custom tools" and "IMGUI pitfalls") before writing GUI code.
2. Put pure logic (validation, parsing, code generation) in `public static` methods and write EditMode tests first.
3. Implement the tab (`IGameCoreDashboardTab`, `IGameCoreFillTab`) in an editor-only assembly of the game; layout =
   toolbar → split or list (ExpandHeight) → status bar, built from `GameCoreEditorUI`. Add `[MenuItem]` entries for the
   Hub (`GameCoreDashboardWindow.Open("<id>")`) and a standalone window (`GameCoreToolWindow.Open<T>`).
4. Every destructive button asks for confirmation; every asset edit is undoable.

## 4. Verify before saying done
- EditMode tests pass, including a real GUI pass: run tests with a graphics device (not `-nographics`), or the GUI tests
  are only skipped.
- Look at the tool in the running Editor through Unity MCP / screenshots at ~900 px and full width: no clipped text,
  no column under the scrollbar, lists fill the height, empty states explain the next step.
- Report what was checked by hand and what was not.
