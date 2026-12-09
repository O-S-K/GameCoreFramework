/**
 * GameCore SheetGuard — Safe Append-Only Google Apps Script API for AI Agents & Tools.
 *
 * Safety Invariants:
 * 1. Dry-run by default (`dryRun !== false`): returns exact planned diff without mutating the sheet.
 * 2. Append-only: can ONLY create tabs, append new columns, and append new rows.
 *    NEVER overwrites or deletes existing designer data!
 * 3. Acquires LockService.getDocumentLock() before any write to prevent race conditions.
 * 4. Logs every committed write to an `_AuditLog` tab with timestamp, actor, and diff summary.
 * 5. Requires a shared secret token configured in Script Properties (`SHEETGUARD_TOKEN`).
 */

function doPost(e) {
  try {
    var payload = JSON.parse(e.postData.contents || "{}");
    var expectedToken = PropertiesService.getScriptProperties().getProperty("SHEETGUARD_TOKEN");
    if (!expectedToken || payload.token !== expectedToken) {
      return jsonResponse({ ok: false, error: "Unauthorized: invalid or missing token." });
    }

    var action = payload.action || "";
    var dryRun = payload.dryRun !== false; // Default TRUE for safety!
    var actor = payload.actor || "ai-agent";
    var sheetName = (payload.sheetName || "").trim();

    if (!sheetName || sheetName === "_AuditLog") {
      return jsonResponse({ ok: false, error: "Invalid or protected sheetName." });
    }

    var lock = LockService.getDocumentLock();
    if (!lock.tryLock(15000)) {
      return jsonResponse({ ok: false, error: "Could not acquire document lock. Retry shortly." });
    }

    try {
      var ss = SpreadsheetApp.getActiveSpreadsheet();
      var result;

      if (action === "create_tab") {
        result = handleCreateTab(ss, sheetName, payload.headers || [], dryRun);
      } else if (action === "append_columns") {
        result = handleAppendColumns(ss, sheetName, payload.columns || [], dryRun);
      } else if (action === "append_rows") {
        result = handleAppendRows(ss, sheetName, payload.rows || [], dryRun);
      } else {
        return jsonResponse({ ok: false, error: "Unsupported action. Allowed: create_tab, append_columns, append_rows." });
      }

      if (!dryRun && result.ok) {
        appendAuditLog(ss, actor, action, sheetName, result.summary || "");
      }

      return jsonResponse(result);
    } finally {
      lock.releaseLock();
    }
  } catch (err) {
    return jsonResponse({ ok: false, error: String(err) });
  }
}

function handleCreateTab(ss, sheetName, headers, dryRun) {
  if (ss.getSheetByName(sheetName)) {
    return { ok: false, error: "Tab '" + sheetName + "' already exists. SheetGuard never overwrites tabs." };
  }
  if (!Array.isArray(headers) || headers.length === 0) {
    return { ok: false, error: "headers[] must be a non-empty array." };
  }

  var diff = { action: "create_tab", sheetName: sheetName, headers: headers };
  if (dryRun) {
    return { ok: true, dryRun: true, diff: diff, summary: "Would create tab '" + sheetName + "' with " + headers.length + " columns." };
  }

  var sheet = ss.insertSheet(sheetName);
  sheet.appendRow(headers);
  sheet.setFrozenRows(1);
  return { ok: true, dryRun: false, diff: diff, summary: "Created tab '" + sheetName + "' (" + headers.length + " cols)." };
}

function handleAppendColumns(ss, sheetName, columns, dryRun) {
  var sheet = ss.getSheetByName(sheetName);
  if (!sheet) {
    return { ok: false, error: "Tab '" + sheetName + "' does not exist." };
  }
  var lastCol = Math.max(1, sheet.getLastColumn());
  var existing = sheet.getRange(1, 1, 1, lastCol).getValues()[0].map(function (h) { return String(h).trim(); });
  var toAdd = columns.filter(function (c) { return c && existing.indexOf(String(c).trim()) === -1; });

  if (toAdd.length === 0) {
    return { ok: true, dryRun: dryRun, diff: { addedColumns: [] }, summary: "All requested columns already exist." };
  }

  if (dryRun) {
    return { ok: true, dryRun: true, diff: { sheetName: sheetName, addedColumns: toAdd }, summary: "Would append " + toAdd.length + " column(s): " + toAdd.join(", ") };
  }

  var startCol = sheet.getLastColumn() + 1;
  sheet.getRange(1, startCol, 1, toAdd.length).setValues([toAdd]);
  return { ok: true, dryRun: false, diff: { sheetName: sheetName, addedColumns: toAdd }, summary: "Appended columns: " + toAdd.join(", ") };
}

function handleAppendRows(ss, sheetName, rows, dryRun) {
  var sheet = ss.getSheetByName(sheetName);
  if (!sheet) {
    return { ok: false, error: "Tab '" + sheetName + "' does not exist." };
  }
  if (!Array.isArray(rows) || rows.length === 0) {
    return { ok: false, error: "rows[] must be a non-empty array of row objects." };
  }

  var lastCol = sheet.getLastColumn();
  if (lastCol <= 0) {
    return { ok: false, error: "Tab '" + sheetName + "' has no header row." };
  }

  var headers = sheet.getRange(1, 1, 1, lastCol).getValues()[0].map(function (h) { return String(h).trim(); });
  var matrix = rows.map(function (rowObj) {
    return headers.map(function (h) {
      return rowObj.hasOwnProperty(h) && rowObj[h] !== null && rowObj[h] !== undefined ? rowObj[h] : "";
    });
  });

  if (dryRun) {
    return {
      ok: true,
      dryRun: true,
      diff: { sheetName: sheetName, headers: headers, rowsToAppend: matrix.length, preview: matrix.slice(0, 5) },
      summary: "Would append " + matrix.length + " row(s) to '" + sheetName + "'."
    };
  }

  var startRow = sheet.getLastRow() + 1;
  sheet.getRange(startRow, 1, matrix.length, headers.length).setValues(matrix);
  return {
    ok: true,
    dryRun: false,
    diff: { sheetName: sheetName, appendedRows: matrix.length, startRow: startRow },
    summary: "Appended " + matrix.length + " row(s) starting at row " + startRow + "."
  };
}

function appendAuditLog(ss, actor, action, sheetName, summary) {
  var log = ss.getSheetByName("_AuditLog");
  if (!log) {
    log = ss.insertSheet("_AuditLog");
    log.appendRow(["TimestampUTC", "Actor", "Action", "SheetName", "Summary"]);
    log.setFrozenRows(1);
  }
  log.appendRow([new Date().toISOString(), actor, action, sheetName, summary]);
}

function jsonResponse(obj) {
  return ContentService.createTextOutput(JSON.stringify(obj)).setMimeType(ContentService.MimeType.JSON);
}
