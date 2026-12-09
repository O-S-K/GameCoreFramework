#if UNITY_EDITOR
using System.Collections.Generic;
using System.Text;

namespace GameCore.Editor.Data
{
    /// <summary>
    /// Zero-dependency RFC-4180 compliant CSV parser.
    /// Supports UTF-8 BOM stripping, quoted fields with escaped "", embedded commas/newlines,
    /// and skips completely blank lines or '#' comment rows.
    /// </summary>
    public static class CsvTableParser
    {
        public static List<List<string>> Parse(string csvText)
        {
            var rows = new List<List<string>>();
            if (string.IsNullOrEmpty(csvText))
                return rows;

            // Strip UTF-8 BOM if present
            int start = (csvText.Length > 0 && csvText[0] == '\uFEFF') ? 1 : 0;

            var currentRow = new List<string>();
            var cell = new StringBuilder(64);
            bool inQuotes = false;

            for (int i = start; i < csvText.Length; i++)
            {
                char c = csvText[i];

                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < csvText.Length && csvText[i + 1] == '"')
                        {
                            cell.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        cell.Append(c);
                    }
                }
                else
                {
                    if (c == '"')
                    {
                        inQuotes = true;
                    }
                    else if (c == ',')
                    {
                        currentRow.Add(cell.ToString());
                        cell.Length = 0;
                    }
                    else if (c == '\r' || c == '\n')
                    {
                        if (c == '\r' && i + 1 < csvText.Length && csvText[i + 1] == '\n')
                            i++;

                        currentRow.Add(cell.ToString());
                        cell.Length = 0;
                        FlushRowIfNonEmpty(rows, currentRow);
                        currentRow = new List<string>();
                    }
                    else
                    {
                        cell.Append(c);
                    }
                }
            }

            if (cell.Length > 0 || currentRow.Count > 0)
            {
                currentRow.Add(cell.ToString());
                FlushRowIfNonEmpty(rows, currentRow);
            }

            return rows;
        }

        private static void FlushRowIfNonEmpty(List<List<string>> rows, List<string> row)
        {
            bool hasNonEmpty = false;
            for (int i = 0; i < row.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(row[i]))
                {
                    hasNonEmpty = true;
                    break;
                }
            }

            if (!hasNonEmpty) return;

            // Skip comment rows starting with '#'
            if (row[0].TrimStart().StartsWith("#"))
                return;

            rows.Add(row);
        }
    }
}
#endif
