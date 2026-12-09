#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using GameCore.Abstractions;
using GameCore.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

namespace GameCore.Editor.Data
{
    public sealed class DataBakeReport
    {
        public string TableName;
        public int RowCount;
        public string ContentHash;
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> Warnings = new List<string>();

        public bool Success => Errors.Count == 0;
    }

    /// <summary>
    /// Full-error-reporting CSV &amp; Google Sheets -> ScriptableObject DataTable Baker.
    /// Reports ALL schema errors, parse errors, duplicate keys, and row invariant failures in a single pass.
    /// </summary>
    public static class DataTableBaker
    {
        private sealed class FieldColumnBinding
        {
            public FieldInfo Field;
            public string ColumnName;
            public bool Required;
            public string DefaultValue;
            public int ColumnIndex;
        }

        public static DataBakeReport BakeFromLocalCsv(DataTableBaseSO table, bool saveAsset = true)
        {
            var report = new DataBakeReport { TableName = table != null ? table.name : "(null)" };
            if (table == null)
            {
                report.Errors.Add("DataTableBaseSO is null.");
                return report;
            }

            if (string.IsNullOrWhiteSpace(table.SourceCsvPath))
            {
                report.Errors.Add($"[{table.name}] SourceCsvPath is empty.");
                return report;
            }

            if (!File.Exists(table.SourceCsvPath))
            {
                report.Errors.Add($"[{table.name}] CSV file not found: {table.SourceCsvPath}");
                return report;
            }

            string csvText = File.ReadAllText(table.SourceCsvPath, Encoding.UTF8);
            return BakeFromCsvText(table, csvText, saveAsset);
        }

        public static DataBakeReport BakeFromGoogleSheetSync(DataTableBaseSO table, bool saveAsset = true)
        {
            var report = new DataBakeReport { TableName = table != null ? table.name : "(null)" };
            if (table == null)
            {
                report.Errors.Add("DataTableBaseSO is null.");
                return report;
            }

            if (string.IsNullOrWhiteSpace(table.GoogleSheetCsvUrl))
            {
                report.Errors.Add($"[{table.name}] GoogleSheetCsvUrl is empty.");
                return report;
            }

            using (var req = UnityWebRequest.Get(table.GoogleSheetCsvUrl.Trim()))
            {
                req.timeout = 20;
                var op = req.SendWebRequest();
                while (!op.isDone)
                {
                    System.Threading.Thread.Sleep(15);
                }

                if (req.result != UnityWebRequest.Result.Success)
                {
                    report.Errors.Add($"[{table.name}] Failed to fetch Google Sheet CSV: {req.error} (HTTP {req.responseCode})");
                    return report;
                }

                string csvText = req.downloadHandler.text;
                if (!string.IsNullOrWhiteSpace(table.SourceCsvPath))
                {
                    string dir = Path.GetDirectoryName(table.SourceCsvPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);
                    File.WriteAllText(table.SourceCsvPath, csvText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                }

                return BakeFromCsvText(table, csvText, saveAsset);
            }
        }

        public static DataBakeReport BakeFromCsvText(DataTableBaseSO table, string csvText, bool saveAsset = true)
        {
            var report = new DataBakeReport { TableName = table != null ? table.name : "(null)" };
            if (table == null)
            {
                report.Errors.Add("DataTableBaseSO is null.");
                return report;
            }

            var grid = CsvTableParser.Parse(csvText);
            if (grid.Count == 0)
            {
                report.Errors.Add($"[{table.name}] CSV is empty (no header row).");
                return report;
            }

            // 1. Header mapping (case-insensitive)
            var headers = grid[0];
            var headerMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int c = 0; c < headers.Count; c++)
            {
                string h = headers[c]?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(h)) continue;
                if (headerMap.ContainsKey(h))
                    report.Warnings.Add($"[{table.name}] Duplicate column header '{h}' at column {c + 1}.");
                else
                    headerMap[h] = c;
            }

            // 2. Discover target row fields
            Type rowType = table.RowType;
            var bindings = BuildBindings(rowType, headerMap, report, table.name);

            if (bindings.Count == 0)
            {
                report.Errors.Add($"[{table.name}] Row type '{rowType.Name}' has no serializable fields to bind.");
                return report;
            }

            // 3. Parse EVERY row & collect ALL errors in one pass
            var bakedList = new ArrayList(Math.Max(0, grid.Count - 1));
            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            PropertyInfo idProp = rowType.GetProperty("Id", BindingFlags.Public | BindingFlags.Instance);
            PropertyInfo variantProp = rowType.GetProperty("Variant", BindingFlags.Public | BindingFlags.Instance);
            var rowValidationErrors = new List<string>(4);

            for (int r = 1; r < grid.Count; r++)
            {
                var rowCells = grid[r];
                int csvLineNum = r + 1;
                object instance = Activator.CreateInstance(rowType);

                for (int b = 0; b < bindings.Count; b++)
                {
                    var binding = bindings[b];
                    string rawVal;
                    if (binding.ColumnIndex >= 0 && binding.ColumnIndex < rowCells.Count)
                        rawVal = rowCells[binding.ColumnIndex]?.Trim() ?? string.Empty;
                    else
                        rawVal = binding.DefaultValue ?? string.Empty;

                    if (string.IsNullOrEmpty(rawVal) && !string.IsNullOrEmpty(binding.DefaultValue))
                        rawVal = binding.DefaultValue;

                    if (TryParseValue(rawVal, binding.Field.FieldType, out object parsed, out string err))
                    {
                        binding.Field.SetValue(instance, parsed);
                    }
                    else
                    {
                        report.Errors.Add($"[{table.name}] Row {csvLineNum}, Col '{binding.ColumnName}': value '{rawVal}' -> {err}");
                    }
                }

                // Duplicate key check (scoped per Variant so A/B overrides can share an Id!)
                if (idProp != null)
                {
                    object idVal = idProp.GetValue(instance);
                    string variantVal = variantProp != null ? (variantProp.GetValue(instance) as string ?? string.Empty) : string.Empty;
                    string compositeKey = $"{variantVal}::{idVal}";
                    if (!seenKeys.Add(compositeKey))
                    {
                        report.Errors.Add($"[{table.name}] Row {csvLineNum}: Duplicate key '{idVal}' in variant '{(string.IsNullOrEmpty(variantVal) ? "base" : variantVal)}'.");
                    }
                }

                // Optional custom designer balance validation
                if (instance is IDataRowValidatable validatable)
                {
                    rowValidationErrors.Clear();
                    validatable.ValidateRow(rowValidationErrors);
                    for (int e = 0; e < rowValidationErrors.Count; e++)
                        report.Errors.Add($"[{table.name}] Row {csvLineNum}: {rowValidationErrors[e]}");
                }

                bakedList.Add(instance);
            }

            report.RowCount = bakedList.Count;
            report.ContentHash = ComputeShortSha256(csvText);

            if (!report.Success)
                return report;

            table.ApplyBakedRows(bakedList, report.ContentHash, DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss 'UTC'"));
            if (saveAsset && EditorUtility.IsPersistent(table))
            {
                EditorUtility.SetDirty(table);
                AssetDatabase.SaveAssets();
            }

            return report;
        }

        public static List<DataBakeReport> BakeAllInProject()
        {
            var results = new List<DataBakeReport>();
            string[] guids = AssetDatabase.FindAssets("t:DataTableBaseSO");
            for (int i = 0; i < guids.Length; i++)
            {
                var table = AssetDatabase.LoadAssetAtPath<DataTableBaseSO>(AssetDatabase.GUIDToAssetPath(guids[i]));
                if (table == null) continue;
                if (!string.IsNullOrWhiteSpace(table.SourceCsvPath) && File.Exists(table.SourceCsvPath))
                    results.Add(BakeFromLocalCsv(table, saveAsset: false));
                else if (!string.IsNullOrWhiteSpace(table.GoogleSheetCsvUrl))
                    results.Add(BakeFromGoogleSheetSync(table, saveAsset: false));
            }
            AssetDatabase.SaveAssets();
            return results;
        }

        private static List<FieldColumnBinding> BuildBindings(
            Type rowType,
            Dictionary<string, int> headerMap,
            DataBakeReport report,
            string tableName)
        {
            var list = new List<FieldColumnBinding>();
            var fields = rowType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo f = fields[i];
                if (f.IsStatic || f.IsInitOnly) continue;
                if (f.GetCustomAttribute<NonSerializedAttribute>() != null) continue;

                var colAttr = f.GetCustomAttribute<DataColumnAttribute>();
                bool isUnitySerialized = f.IsPublic || f.GetCustomAttribute<SerializeField>() != null;
                if (colAttr == null && !isUnitySerialized) continue;

                string colName = colAttr != null && !string.IsNullOrWhiteSpace(colAttr.ColumnName)
                    ? colAttr.ColumnName.Trim()
                    : f.Name.TrimStart('_');

                bool required = colAttr != null ? colAttr.Required : !string.Equals(colName, "Variant", StringComparison.OrdinalIgnoreCase);
                string defaultVal = colAttr?.DefaultValue;

                int colIndex = headerMap.TryGetValue(colName, out int idx) ? idx : -1;
                if (colIndex < 0 && required)
                {
                    report.Errors.Add($"[{tableName}] Missing required column '{colName}' for field '{f.Name}' ({f.FieldType.Name}).");
                }

                list.Add(new FieldColumnBinding
                {
                    Field = f,
                    ColumnName = colName,
                    Required = required,
                    DefaultValue = defaultVal,
                    ColumnIndex = colIndex
                });
            }
            return list;
        }

        private static bool TryParseValue(string raw, Type targetType, out object result, out string error)
        {
            error = null;

            if (targetType == typeof(string))
            {
                result = raw ?? string.Empty;
                return true;
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                result = targetType.IsValueType ? Activator.CreateInstance(targetType) : null;
                if (targetType.IsArray)
                    result = Array.CreateInstance(targetType.GetElementType(), 0);
                return true;
            }

            if (targetType == typeof(int))
            {
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) { result = v; return true; }
                error = "expected int"; result = 0; return false;
            }
            if (targetType == typeof(long))
            {
                if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v)) { result = v; return true; }
                error = "expected long"; result = 0L; return false;
            }
            if (targetType == typeof(float))
            {
                if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) { result = v; return true; }
                error = "expected float"; result = 0f; return false;
            }
            if (targetType == typeof(double))
            {
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) { result = v; return true; }
                error = "expected double"; result = 0d; return false;
            }
            if (targetType == typeof(bool))
            {
                if (raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw.Equals("yes", StringComparison.OrdinalIgnoreCase))
                { result = true; return true; }
                if (raw == "0" || raw.Equals("false", StringComparison.OrdinalIgnoreCase) || raw.Equals("no", StringComparison.OrdinalIgnoreCase))
                { result = false; return true; }
                error = "expected bool (true/false/1/0)"; result = false; return false;
            }
            if (targetType.IsEnum)
            {
                try
                {
                    result = Enum.Parse(targetType, raw, ignoreCase: true);
                    return true;
                }
                catch
                {
                    error = $"expected enum {targetType.Name}";
                    result = Activator.CreateInstance(targetType);
                    return false;
                }
            }
            if (targetType == typeof(Color))
            {
                if (ColorUtility.TryParseHtmlString(raw.StartsWith("#") ? raw : "#" + raw, out Color c)) { result = c; return true; }
                error = "expected hex color (#RRGGBB or #RRGGBBAA)"; result = Color.white; return false;
            }
            if (targetType == typeof(Vector2))
            {
                string[] parts = raw.Split('|', ';');
                if (parts.Length == 2 &&
                    float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                    float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y))
                { result = new Vector2(x, y); return true; }
                error = "expected Vector2 as 'x|y'"; result = Vector2.zero; return false;
            }
            if (targetType == typeof(Vector3))
            {
                string[] parts = raw.Split('|', ';');
                if (parts.Length == 3 &&
                    float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                    float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) &&
                    float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                { result = new Vector3(x, y, z); return true; }
                error = "expected Vector3 as 'x|y|z'"; result = Vector3.zero; return false;
            }
            if (targetType.IsArray)
            {
                Type elemType = targetType.GetElementType();
                string[] parts = raw.Split(new[] { '|', ';' }, StringSplitOptions.RemoveEmptyEntries);
                Array arr = Array.CreateInstance(elemType, parts.Length);
                for (int i = 0; i < parts.Length; i++)
                {
                    if (!TryParseValue(parts[i].Trim(), elemType, out object elemVal, out string elemErr))
                    {
                        error = $"array element [{i}]: {elemErr}";
                        result = arr;
                        return false;
                    }
                    arr.SetValue(elemVal, i);
                }
                result = arr;
                return true;
            }

            error = $"unsupported field type '{targetType.Name}'";
            result = null;
            return false;
        }

        private static string ComputeShortSha256(string input)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(input ?? string.Empty));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
#endif
