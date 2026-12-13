---
name: gamecore-data-table
description: Design, validate, safely append via SheetGuard (dry-run first), and bake CSV / Google Sheets into typed GameCore DataTableSO assets with A/B variant support.
---

# GameCore Data Table & Baker Pipeline

Use this skill whenever adding or modifying a game balance/config data table.
For hand-edited settings objects (not row/column data), use `[GameCoreSettings]` instead (skill `gamecore-editor-tools`).

## Architecture
- Runtime base: `GameCore.Data.DataTableSO<TKey, TRow>` (`IDataRow<TKey>`, optional `IDataRowValidatable`, `[DataColumn]`).
- Editor baker: `GameCore.Editor.Data.DataTableBaker` (collects ALL schema/parse/duplicate/invariant errors in one pass).
- Dashboard UI: `GameCore -> Dashboard (Hub) -> Data Tables & Baker`.
- Safe Google Sheet writes: `Tools~/SheetGuard/Code.gs` (append-only, dry-run by default, `_AuditLog`).

## Workflow
1. **Define Schema & Row Type:**
   - Create `[Serializable] public sealed class <Name>Row : IDataRow<string>, IDataRowValidatable` (or `int` key).
   - Annotate every column with `[DataColumn("ExactHeaderName", Required = true)]`.
   - Include optional `[DataColumn("Variant", Required = false)] public string Variant;` for A/B testing overrides.
   - Implement `ValidateRow(List<string> errors)` to enforce designer invariants (e.g., `Hp > 0`, `Cost >= 0`).
   - Create `public sealed class <Name>TableSO : DataTableSO<string, <Name>Row> { }`.
2. **If Writing to Google Sheets (SheetGuard):**
   - ALWAYS call SheetGuard with `"dryRun": true` first.
   - Present the returned `diff` to the developer for approval.
   - Only send `"dryRun": false` after explicit approval. Never overwrite or delete existing rows.
3. **Bake into ScriptableObject:**
   - Create `<Name>TableSO.asset` and register it in `DataCatalogSO`.
   - Configure `SourceCsvPath` (e.g. `Assets/Data/Tables/<Name>.csv`) and/or `GoogleSheetCsvUrl`.
   - Run `DataTableBaker.BakeFromLocalCsv(table)` (or `Pull Sheet` in Dashboard) via Unity MCP.
   - Fix **every** error reported by `DataBakeReport` until `report.Success == true`.
4. **Add EditMode Tests:**
   - Verify base key lookup (`TryGet`), A/B variant override (`TryGet(id, out row, "exp_b")`), fallback to base when variant has no override, and invalid CSV error reporting.
