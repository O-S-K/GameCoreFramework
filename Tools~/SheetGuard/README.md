# GameCore SheetGuard (Google Apps Script)

Safe **append-only** write gateway so AI agents and build tools can add new tabs, columns, and rows to your design Google Sheet without risking overwriting or deleting designer data.

## Setup (3 Minutes)
1. Open your design Google Sheet → **Extensions → Apps Script**.
2. Paste the contents of `Code.gs`.
3. Go to **Project Settings → Script Properties** → Add `SHEETGUARD_TOKEN` = `<strong-random-secret>`.
4. Click **Deploy → New Deployment → Web App** (Execute as: *Me*, Access: *Anyone with link*).
5. Copy the Web App URL into your local `.env` (never commit secrets to Git).

## Usage (Always Dry-Run First!)
```json
POST <WEB_APP_URL>
{
  "token": "<SHEETGUARD_TOKEN>",
  "actor": "gamecore-agent",
  "action": "append_rows",
  "sheetName": "Enemies",
  "dryRun": true,
  "rows": [
    { "Id": "goblin_archer", "Hp": 120, "Speed": 4.2, "Variant": "" }
  ]
}
```
Review the returned `diff`, then re-send with `"dryRun": false` to commit and log to `_AuditLog`.
To bake into Unity, paste the Google Sheet CSV export URL (`https://docs.google.com/spreadsheets/d/<SHEET_ID>/export?format=csv&gid=<GID>`) into your `DataTableSO` asset and click **Pull Sheet** in `GameCore -> Dashboard (Hub) -> Data Tables & Baker`.
