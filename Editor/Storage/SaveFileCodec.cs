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
    /// <summary>What a save file turned out to contain once its layers were peeled off.</summary>
    public sealed class SaveFileContent
    {
        /// <summary>Layer the file is wrapped in: "GCA3", "GCA2" or null when it is not encrypted with a known header.</summary>
        public string EncryptionHeader;
        public bool Encrypted;
        public bool Compressed;
        /// <summary>True when the decoded bytes are not readable text (custom binary payloads).</summary>
        public bool IsBinary;
        /// <summary>Decoded text, pretty-printed when it is JSON. Null when decoding failed.</summary>
        public string Text;
        public bool IsJson;
        public int RawLength;
        public int DecodedLength;
        /// <summary>Why decoding stopped, or null when it succeeded.</summary>
        public string Error;

        public bool Ok => Error == null;

        public string DescribeLayers()
        {
            var parts = new List<string>(3);
            if (Encrypted) parts.Add("AES-256 (" + (EncryptionHeader ?? "legacy") + ")");
            if (Compressed) parts.Add("GZip");
            parts.Add(IsBinary ? "binary" : (IsJson ? "JSON" : "text"));
            return string.Join(" → ", parts);
        }
    }

    /// <summary>
    /// Reads and writes GameCore save files outside Play Mode. The layers are detected from the bytes themselves
    /// (AES header "GCA3"/"GCA2", GZip magic 1F 8B), so the tool does not need to know the options a save was written with.
    /// </summary>
    public static class SaveFileCodec
    {
        public static bool HasAesHeader(byte[] raw, out string header)
        {
            header = null;
            if (raw == null || raw.Length < 4) return false;
            if (raw[0] == 'G' && raw[1] == 'C' && raw[2] == 'A' && (raw[3] == '3' || raw[3] == '2'))
            {
                header = "GCA" + (char)raw[3];
                return true;
            }
            return false;
        }

        public static bool HasGZipHeader(byte[] raw) => raw != null && raw.Length > 2 && raw[0] == 0x1F && raw[1] == 0x8B;

        /// <summary>
        /// Peels encryption and compression off <paramref name="raw"/>. Set <paramref name="assumeLegacyEncrypted"/> for
        /// saves written before the "GCA2" header existed; those cannot be told apart from plain binary data.
        /// </summary>
        public static SaveFileContent Decode(byte[] raw, string passphrase, bool assumeLegacyEncrypted = false)
        {
            var content = new SaveFileContent { RawLength = raw?.Length ?? 0 };
            if (raw == null || raw.Length == 0)
            {
                content.Error = "The file is empty.";
                return content;
            }

            byte[] bytes = raw;
            bool hasHeader = HasAesHeader(bytes, out string header);
            if (hasHeader || assumeLegacyEncrypted)
            {
                content.Encrypted = true;
                content.EncryptionHeader = header;
                if (string.IsNullOrEmpty(passphrase))
                {
                    content.Error = "This save is encrypted. Enter the passphrase the game uses to read it.";
                    return content;
                }

                try
                {
                    bytes = new AesEncryptor(passphrase).Decrypt(bytes);
                }
                catch (Exception ex)
                {
                    content.Error = "Could not decrypt: wrong passphrase, or the file was modified. (" + ex.Message + ")";
                    return content;
                }
            }

            if (HasGZipHeader(bytes))
            {
                content.Compressed = true;
                try
                {
                    bytes = new GZipCompressor().Decompress(bytes);
                }
                catch (Exception ex)
                {
                    content.Error = "Could not decompress: " + ex.Message;
                    return content;
                }
            }

            content.DecodedLength = bytes.Length;
            if (!LooksLikeText(bytes))
            {
                content.IsBinary = true;
                content.Text = ToHexPreview(bytes, 512);
                return content;
            }

            string text = new UTF8Encoding(false).GetString(StripBom(bytes));
            content.Text = TryPrettyPrintJson(text, out string pretty) ? pretty : text;
            content.IsJson = pretty != null;
            return content;
        }

        /// <summary>Builds the bytes for a save file from edited text, applying the same layers the file had.</summary>
        public static byte[] Encode(string text, bool encrypt, bool compress, string passphrase)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            byte[] bytes = new UTF8Encoding(false).GetBytes(text);
            if (compress) bytes = new GZipCompressor().Compress(bytes);
            if (encrypt)
            {
                if (string.IsNullOrEmpty(passphrase))
                    throw new InvalidOperationException("A passphrase is required to write an encrypted save.");
                bytes = new AesEncryptor(passphrase).Encrypt(bytes);
            }
            return bytes;
        }

        /// <summary>Null when <paramref name="text"/> parses as JSON, otherwise the parser's message.</summary>
        public static string ValidateJson(string text)
        {
            try
            {
                JToken.Parse(text);
                return null;
            }
            catch (JsonReaderException ex)
            {
                return ex.Message;
            }
        }

        public static bool TryPrettyPrintJson(string text, out string pretty)
        {
            pretty = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            char first = text.TrimStart()[0];
            if (first != '{' && first != '[') return false;
            try
            {
                pretty = JToken.Parse(text).ToString(Formatting.Indented);
                return true;
            }
            catch (JsonReaderException)
            {
                return false;
            }
        }

        /// <summary>Folder a storage location resolves to on this machine (PlayerPrefs has none).</summary>
        public static string ResolveRoot(StorageLocation location, string customRoot = null)
        {
            switch (location)
            {
                case StorageLocation.PersistentData: return Application.persistentDataPath;
                case StorageLocation.TemporaryCache: return Application.temporaryCachePath;
                case StorageLocation.StreamingAssets: return Application.streamingAssetsPath;
                case StorageLocation.DataPath: return Application.dataPath;
                case StorageLocation.CustomPath:
                    return string.IsNullOrEmpty(customRoot) ? Application.persistentDataPath : customRoot;
                default: return null;
            }
        }

        public static string ResolveFolder(StorageLocation location, string subFolder, string customRoot = null)
        {
            string root = ResolveRoot(location, customRoot);
            if (root == null) return null;
            return string.IsNullOrWhiteSpace(subFolder) ? root : Path.Combine(root, subFolder);
        }

        /// <summary>
        /// Looks for a save passphrase typed into a GameCoreRoot or StorageInstallerBehaviour in the open scenes.
        /// Returns null when none is set (the game then gets its key from an ISaveKeyProvider at runtime).
        /// </summary>
        public static string FindScenePassphrase(out string source)
        {
            source = null;
            foreach (var behaviour in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (behaviour == null) continue;
                if (!(behaviour is GameCoreRoot) && !(behaviour is StorageInstallerBehaviour)) continue;

                using (var so = new SerializedObject(behaviour))
                {
                    SerializedProperty prop = so.FindProperty("_encryptionKey") ?? so.FindProperty("_encryptionPassphrase");
                    if (prop != null && prop.propertyType == SerializedPropertyType.String && !string.IsNullOrEmpty(prop.stringValue))
                    {
                        source = behaviour.GetType().Name + " on '" + behaviour.name + "'";
                        return prop.stringValue;
                    }
                }
            }
            return null;
        }

        private static byte[] StripBom(byte[] bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                var trimmed = new byte[bytes.Length - 3];
                Buffer.BlockCopy(bytes, 3, trimmed, 0, trimmed.Length);
                return trimmed;
            }
            return bytes;
        }

        private static bool LooksLikeText(byte[] bytes)
        {
            int sample = Math.Min(bytes.Length, 4096);
            for (int i = 0; i < sample; i++)
            {
                byte b = bytes[i];
                if (b == 0) return false;
                if (b < 0x09 || (b > 0x0D && b < 0x20)) return false;
            }

            try
            {
                new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, 0, sample == bytes.Length ? sample : TrimToCharBoundary(bytes, sample));
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        // Avoids cutting a multi-byte UTF-8 character in half when only a prefix is validated.
        private static int TrimToCharBoundary(byte[] bytes, int length)
        {
            while (length > 0 && (bytes[length] & 0xC0) == 0x80) length--;
            return length;
        }

        private static string ToHexPreview(byte[] bytes, int max)
        {
            int count = Math.Min(bytes.Length, max);
            var sb = new StringBuilder(count * 3 + 64);
            for (int i = 0; i < count; i++)
            {
                sb.Append(bytes[i].ToString("X2"));
                sb.Append((i + 1) % 16 == 0 ? '\n' : ' ');
            }
            if (bytes.Length > count) sb.Append("\n… ").Append(bytes.Length - count).Append(" more bytes");
            return sb.ToString();
        }
    }
}
