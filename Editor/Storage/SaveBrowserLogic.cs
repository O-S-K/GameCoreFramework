#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GameCore.Abstractions;
using GameCore.Storage;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Storage
{
    /// <summary>What a file in a save folder is, judged from its name.</summary>
    public enum SaveFileKind
    {
        Save = 0,
        /// <summary>"name.ext.bak": the previous version kept by the backend.</summary>
        Backup = 1,
        /// <summary>"name.ext.corrupt": a save the game could not read and set aside.</summary>
        Corrupt = 2,
        /// <summary>"name.ext.guid.tmp": an interrupted atomic write.</summary>
        Temp = 3
    }

    /// <summary>File-type filter of the save browser.</summary>
    public enum SaveFileFilter
    {
        All = 0,
        Json = 1,
        Xml = 2,
        Dat = 3,
        Other = 4
    }

    /// <summary>Layers that can be recognised from the first bytes of a save.</summary>
    [Flags]
    public enum SaveFileLayers
    {
        None = 0,
        Aes = 1,
        GZip = 2
    }

    /// <summary>Default storage options typed into a GameCoreRoot or StorageInstallerBehaviour of the open scene.</summary>
    public struct SceneStorageConfig
    {
        /// <summary>Component type and object name, e.g. "GameCoreRoot on 'Bootstrap'".</summary>
        public string Source;
        public StorageLocation Location;
        public string SubFolder;
        public bool Encrypt;
        public bool Compress;
    }

    /// <summary>GUI-free logic of the save data browser, kept static so it can be unit-tested without a window.</summary>
    public static class SaveBrowserLogic
    {
        /// <summary>Saves above this size are only loaded into the text editor on request.</summary>
        public const long LargeFileBytes = 2L * 1024L * 1024L;

        /// <summary>How many bytes "Raw (hex)" shows.</summary>
        public const int HexPreviewBytes = 4096;

        /// <summary>Classifies a file name by its suffix (.bak / .corrupt / .tmp, case-insensitive); anything else is a save.</summary>
        public static SaveFileKind ClassifyFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return SaveFileKind.Save;
            if (fileName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) return SaveFileKind.Backup;
            if (fileName.EndsWith(".corrupt", StringComparison.OrdinalIgnoreCase)) return SaveFileKind.Corrupt;
            if (fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return SaveFileKind.Temp;
            return SaveFileKind.Save;
        }

        /// <summary>
        /// Name of the save a backup / corrupt / temp file belongs to: "a.dat.bak" → "a.dat",
        /// "a.dat.0123…cdef.tmp" → "a.dat". A plain save name is returned unchanged.
        /// </summary>
        public static string GetPrimaryFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return fileName ?? "";
            switch (ClassifyFileName(fileName))
            {
                case SaveFileKind.Backup: return fileName.Substring(0, fileName.Length - 4);
                case SaveFileKind.Corrupt: return fileName.Substring(0, fileName.Length - 8);
                case SaveFileKind.Temp:
                    string trimmed = fileName.Substring(0, fileName.Length - 4);
                    int dot = trimmed.LastIndexOf('.');
                    // The backend writes "<file>.<32 hex chars>.tmp".
                    if (dot > 0 && trimmed.Length - dot - 1 == 32 && IsHex(trimmed, dot + 1)) trimmed = trimmed.Substring(0, dot);
                    return trimmed;
                default: return fileName;
            }
        }

        /// <summary>
        /// Detects layers from the first bytes of a file: "GCA3"/"GCA2" → Aes, 1F 8B → GZip.
        /// GZip under AES cannot be seen until the file is decrypted, and legacy (header-less) AES is never detected.
        /// </summary>
        public static SaveFileLayers DetectLayers(byte[] header)
        {
            if (header == null) return SaveFileLayers.None;
            if (SaveFileCodec.HasAesHeader(header, out _)) return SaveFileLayers.Aes;
            if (SaveFileCodec.HasGZipHeader(header)) return SaveFileLayers.GZip;
            return SaveFileLayers.None;
        }

        /// <summary>
        /// List filter: <paramref name="search"/> must occur in the file name (case-insensitive, empty matches all) and the
        /// extension must fit <paramref name="filter"/>. Backups, corrupt and temp files are filtered by the save they belong to.
        /// </summary>
        public static bool MatchesFilter(string fileName, SaveFileFilter filter, string search = null)
        {
            if (fileName == null) return false;
            if (!string.IsNullOrEmpty(search) && fileName.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) return false;
            if (filter == SaveFileFilter.All) return true;

            string ext = Path.GetExtension(GetPrimaryFileName(fileName));
            bool json = string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase);
            bool xml = string.Equals(ext, ".xml", StringComparison.OrdinalIgnoreCase);
            bool dat = string.Equals(ext, ".dat", StringComparison.OrdinalIgnoreCase);
            switch (filter)
            {
                case SaveFileFilter.Json: return json;
                case SaveFileFilter.Xml: return xml;
                case SaveFileFilter.Dat: return dat;
                default: return !json && !xml && !dat;
            }
        }

        /// <summary>
        /// Classic hex dump, 16 bytes per line: "00000010  47 43 41 33 …  |GCA3…|". Shows at most <paramref name="maxBytes"/>
        /// bytes and ends with a "… n more bytes" line when the input is longer. Null or empty input gives "".
        /// </summary>
        public static string HexDump(byte[] bytes, int maxBytes = HexPreviewBytes)
        {
            if (bytes == null || bytes.Length == 0 || maxBytes <= 0) return "";
            int count = Math.Min(bytes.Length, maxBytes);
            var sb = new StringBuilder(count * 5 + 64);
            for (int offset = 0; offset < count; offset += 16)
            {
                sb.Append(offset.ToString("X8")).Append("  ");
                for (int i = 0; i < 16; i++)
                {
                    if (offset + i < count) sb.Append(bytes[offset + i].ToString("X2")).Append(' ');
                    else sb.Append("   ");
                    if (i == 7) sb.Append(' ');
                }
                sb.Append(" |");
                for (int i = 0; i < 16 && offset + i < count; i++)
                {
                    byte b = bytes[offset + i];
                    sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
                }
                sb.Append("|\n");
            }
            if (bytes.Length > count) sb.Append("… ").Append(bytes.Length - count).Append(" more bytes");
            return sb.ToString();
        }

        /// <summary>
        /// Finds every occurrence of <paramref name="query"/> in <paramref name="text"/> and returns the 0-based line index of
        /// each one, in document order (a line with two matches appears twice). Empty text or query gives an empty list.
        /// </summary>
        public static List<int> FindMatches(string text, string query, bool ignoreCase = true)
        {
            var lines = new List<int>();
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query)) return lines;

            StringComparison comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            int line = 0;
            int counted = 0;
            int index = text.IndexOf(query, 0, comparison);
            while (index >= 0)
            {
                for (; counted < index; counted++)
                {
                    if (text[counted] == '\n') line++;
                }
                lines.Add(line);
                index = index + query.Length <= text.Length ? text.IndexOf(query, index + query.Length, comparison) : -1;
            }
            return lines;
        }

        /// <summary>
        /// Rewrites JSON on one line without insignificant whitespace. Date-like strings are kept exactly as written.
        /// Throws <see cref="JsonReaderException"/> when <paramref name="json"/> is not valid JSON.
        /// </summary>
        public static string MinifyJson(string json) => ParseJson(json).ToString(Formatting.None);

        /// <summary>Indented counterpart of <see cref="MinifyJson"/>. Throws <see cref="JsonReaderException"/> on invalid JSON.</summary>
        public static string FormatJson(string json) => ParseJson(json).ToString(Formatting.Indented);

        /// <summary>
        /// Null when <paramref name="text"/> is valid JSON; otherwise the parser message, with the 1-based
        /// <paramref name="line"/> and <paramref name="position"/> of the problem (0 when unknown).
        /// </summary>
        public static string ValidateJson(string text, out int line, out int position)
        {
            line = 0;
            position = 0;
            try
            {
                ParseJson(text);
                return null;
            }
            catch (JsonReaderException ex)
            {
                line = ex.LineNumber;
                position = ex.LinePosition;
                return ex.Message;
            }
        }

        /// <summary>
        /// Shortens a path from the left until it fits <paramref name="maxWidth"/>, cutting at folder separators and
        /// prefixing "…" (e.g. "…\\DefaultCompany\\MyGame\\Saves"). The last folder is always kept.
        /// </summary>
        /// <param name="measure">Returns the rendered width of a string.</param>
        public static string ShortenPathLeft(string path, Func<string, float> measure, float maxWidth)
        {
            if (string.IsNullOrEmpty(path) || measure == null || measure(path) <= maxWidth) return path ?? "";

            int cut = 0;
            while (true)
            {
                int next = path.IndexOfAny(new[] { '\\', '/' }, cut + 1);
                if (next < 0 || next >= path.Length - 1) break;
                cut = next;
                string candidate = "…" + path.Substring(cut);
                if (measure(candidate) <= maxWidth) return candidate;
            }
            return cut > 0 ? "…" + path.Substring(cut) : path;
        }

        /// <summary>
        /// Folder to open for <paramref name="folder"/>: the folder itself when it exists, otherwise its nearest existing
        /// parent. Never creates anything. Null when no part of the path exists.
        /// </summary>
        public static string NearestExistingFolder(string folder)
        {
            try
            {
                string current = folder;
                while (!string.IsNullOrEmpty(current))
                {
                    if (Directory.Exists(current)) return current;
                    current = Path.GetDirectoryName(current);
                }
            }
            catch (ArgumentException) { }
            catch (IOException) { }
            return null;
        }

        /// <summary>
        /// Names of the immediate sub-folders of <paramref name="root"/> that directly contain at least one file
        /// (".meta" files do not count), sorted by name. Empty when the root does not exist or cannot be read.
        /// </summary>
        public static List<string> ListSubFoldersWithFiles(string root, int max = 24)
        {
            var result = new List<string>();
            try
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return result;
                foreach (string dir in Directory.GetDirectories(root))
                {
                    try
                    {
                        foreach (string file in Directory.EnumerateFiles(dir))
                        {
                            if (file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                            result.Add(Path.GetFileName(dir));
                            break;
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    if (result.Count >= max) break;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        /// <summary>
        /// Reads up to <paramref name="count"/> bytes from the start of a file without locking out the game
        /// (shared read/write). Returns null when the file cannot be opened.
        /// </summary>
        public static byte[] ReadHeader(string path, int count = 4)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var buffer = new byte[count];
                    int read = stream.Read(buffer, 0, count);
                    if (read == count) return buffer;
                    var trimmed = new byte[Math.Max(0, read)];
                    Buffer.BlockCopy(buffer, 0, trimmed, 0, trimmed.Length);
                    return trimmed;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>
        /// Reads the default storage options from the first GameCoreRoot (preferred) or StorageInstallerBehaviour in the
        /// open scenes. Returns false when the scene has neither.
        /// </summary>
        public static bool TryFindSceneStorageConfig(out SceneStorageConfig config)
        {
            config = default;
            MonoBehaviour target = UnityEngine.Object.FindFirstObjectByType<GameCoreRoot>(FindObjectsInactive.Include);
            if (target == null) target = UnityEngine.Object.FindFirstObjectByType<StorageInstallerBehaviour>(FindObjectsInactive.Include);
            if (target == null) return false;

            using (var so = new SerializedObject(target))
            {
                SerializedProperty loc = so.FindProperty("_saveLocation") ?? so.FindProperty("_defaultLocation");
                SerializedProperty sub = so.FindProperty("_saveSubFolder") ?? so.FindProperty("_defaultSubFolder");
                SerializedProperty enc = so.FindProperty("_encryptSaves") ?? so.FindProperty("_encryptByDefault");
                SerializedProperty zip = so.FindProperty("_compressSaves") ?? so.FindProperty("_compressByDefault");
                if (loc == null || sub == null) return false;

                config.Source = target.GetType().Name + " on '" + target.name + "'";
                config.Location = (StorageLocation)loc.intValue;
                config.SubFolder = sub.stringValue ?? "";
                config.Encrypt = enc != null && enc.boolValue;
                config.Compress = zip != null && zip.boolValue;
                return true;
            }
        }

        // JToken.Parse turns ISO date strings into dates and re-formats them on output; an editor must not do that.
        private static JToken ParseJson(string json)
        {
            using (var reader = new JsonTextReader(new StringReader(json ?? "")))
            {
                reader.DateParseHandling = DateParseHandling.None;
                JToken token = JToken.ReadFrom(reader);
                while (reader.Read())
                {
                    if (reader.TokenType != JsonToken.Comment)
                        throw new JsonReaderException("Additional text encountered after finished reading JSON content. Line " +
                                                      reader.LineNumber + ", position " + reader.LinePosition + ".");
                }
                return token;
            }
        }

        private static bool IsHex(string value, int start)
        {
            for (int i = start; i < value.Length; i++)
            {
                char c = value[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }
    }
}
#endif
