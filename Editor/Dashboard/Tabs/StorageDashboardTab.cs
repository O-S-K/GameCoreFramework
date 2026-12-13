#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using GameCore.Abstractions;
using GameCore.Editor.Storage;
using GameCore.Storage;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// Save data browser: shows where each storage location lives on disk, lists the save files,
    /// and decodes (decrypt + decompress) a selected save so it can be read, edited and written back.
    /// Works outside Play Mode because the layers are detected from the file bytes.
    /// </summary>
    public sealed class StorageDashboardTab : IGameCoreDashboardTab
    {
        private const string PrefsPassphraseSession = "GameCore.Storage.Tab.Passphrase";
        private const string PrefsLocation = "GameCore.Storage.Tab.Location";
        private const string PrefsSubFolder = "GameCore.Storage.Tab.SubFolder";
        private const string PrefsCustomRoot = "GameCore.Storage.Tab.CustomRoot";

        private sealed class Entry
        {
            public string Key;          // file name (files) or prefs key (PlayerPrefs)
            public string FullPath;     // null for PlayerPrefs
            public long Size;
            public DateTime Modified;
            public string Kind;         // "save", "backup", "corrupt", "temp"
        }

        private static readonly StorageLocation[] FileLocations =
        {
            StorageLocation.PersistentData, StorageLocation.TemporaryCache,
            StorageLocation.StreamingAssets, StorageLocation.DataPath
        };

        private readonly List<Entry> _entries = new List<Entry>();
        private StorageLocation _location = StorageLocation.PersistentData;
        private string _subFolder = "Saves";
        private string _customRoot = "";
        private string _passphrase = "";
        private bool _showPassphrase;
        private bool _assumeLegacyEncrypted;
        private string _sceneKeySource;

        private Entry _selected;
        private SaveFileContent _content;
        private string _editText;
        private Vector2 _listScroll;
        private Vector2 _textScroll;
        private string _status;
        private MessageType _statusType = MessageType.None;

        public string Id => "core.storage";
        public string Title => "Storage (Save Data)";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 20;
        public string BadgeText => _entries.Count > 0 ? _entries.Count.ToString() : "";

        public void OnEnable()
        {
            _location = (StorageLocation)EditorPrefs.GetInt(PrefsLocation, (int)StorageLocation.PersistentData);
            _subFolder = EditorPrefs.GetString(PrefsSubFolder, "Saves");
            _customRoot = EditorPrefs.GetString(PrefsCustomRoot, "");
            // The passphrase is kept for this editor session only; it is never written to disk by this tool.
            _passphrase = SessionState.GetString(PrefsPassphraseSession, "");
            Refresh();
        }

        public void OnDisable() { }
        public void OnInspectorUpdate() { }

        public void OnGUI()
        {
            DrawLocationsCard();
            DrawBrowserCard();
            DrawContentCard();
            DrawDangerCard();
        }

        // ---------------------------------------------------------------- locations

        private void DrawLocationsCard()
        {
            GameCoreDashboardStyles.BeginCard(
                "Where saves are stored",
                "StorageOptions.Location decides the root folder; SubFolder is appended to it. " +
                "Encrypted or compressed saves use the .dat extension, plain ones .json / .xml / .txt / .bin.");

            for (int i = 0; i < FileLocations.Length; i++)
            {
                StorageLocation loc = FileLocations[i];
                string root = SaveFileCodec.ResolveRoot(loc);
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(loc.ToString(), EditorStyles.boldLabel, GUILayout.Width(120f));
                EditorGUILayout.SelectableLabel(root, GameCoreDashboardStyles.MutedLabel, GUILayout.Height(16f));
                if (GUILayout.Button("Open", EditorStyles.miniButton, GUILayout.Width(48f)))
                    OpenFolder(root);
                if (GUILayout.Button("Browse", EditorStyles.miniButton, GUILayout.Width(56f)))
                {
                    _location = loc;
                    SaveLocationPrefs();
                    Refresh();
                }
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("PlayerPrefs", EditorStyles.boldLabel, GUILayout.Width(120f));
            EditorGUILayout.LabelField(PlayerPrefsHint(), GameCoreDashboardStyles.MutedLabel);
            if (GUILayout.Button("Browse", EditorStyles.miniButton, GUILayout.Width(56f)))
            {
                _location = StorageLocation.PlayerPrefs;
                SaveLocationPrefs();
                Refresh();
            }
            EditorGUILayout.EndHorizontal();

            DrawSceneConfigHint();
            GameCoreDashboardStyles.EndCard();
        }

        private static string PlayerPrefsHint()
        {
#if UNITY_EDITOR_WIN
            return @"Registry: HKCU\Software\Unity\UnityEditor\" + Application.companyName + @"\" + Application.productName;
#elif UNITY_EDITOR_OSX
            return "~/Library/Preferences/unity." + Application.companyName + "." + Application.productName + ".plist";
#else
            return "~/.config/unity3d/" + Application.companyName + "/" + Application.productName + "/prefs";
#endif
        }

        private void DrawSceneConfigHint()
        {
            GameCoreRoot root = UnityEngine.Object.FindFirstObjectByType<GameCoreRoot>(FindObjectsInactive.Include);
            StorageInstallerBehaviour installer = root == null
                ? UnityEngine.Object.FindFirstObjectByType<StorageInstallerBehaviour>(FindObjectsInactive.Include)
                : null;
            UnityEngine.Object target = root != null ? (UnityEngine.Object)root : installer;
            if (target == null)
            {
                EditorGUILayout.LabelField(
                    "No GameCoreRoot or StorageInstallerBehaviour in the open scene; code-only setups use StorageOptions.Default (PersistentData/Saves).",
                    GameCoreDashboardStyles.MutedLabel);
                return;
            }

            using (var so = new SerializedObject(target))
            {
                SerializedProperty loc = so.FindProperty("_saveLocation") ?? so.FindProperty("_defaultLocation");
                SerializedProperty sub = so.FindProperty("_saveSubFolder") ?? so.FindProperty("_defaultSubFolder");
                SerializedProperty enc = so.FindProperty("_encryptSaves") ?? so.FindProperty("_encryptByDefault");
                SerializedProperty zip = so.FindProperty("_compressSaves") ?? so.FindProperty("_compressByDefault");
                if (loc == null || sub == null) return;

                var sceneLocation = (StorageLocation)loc.enumValueIndex;
                string summary = "Open scene (" + target.GetType().Name + "): " + sceneLocation + " / \"" + sub.stringValue + "\"" +
                                 (enc != null && enc.boolValue ? ", encrypted" : "") +
                                 (zip != null && zip.boolValue ? ", compressed" : "");
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(summary, GameCoreDashboardStyles.MutedLabel);
                if (GUILayout.Button("Use this", EditorStyles.miniButton, GUILayout.Width(64f)))
                {
                    _location = sceneLocation;
                    _subFolder = sub.stringValue;
                    SaveLocationPrefs();
                    Refresh();
                }
                EditorGUILayout.EndHorizontal();
            }
        }

        // ---------------------------------------------------------------- browser

        private void DrawBrowserCard()
        {
            GameCoreDashboardStyles.BeginCard("Save files");

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.BeginHorizontal();
            _location = (StorageLocation)EditorGUILayout.EnumPopup(_location, GUILayout.Width(140f));
            EditorGUILayout.LabelField("Sub folder", GUILayout.Width(66f));
            _subFolder = EditorGUILayout.TextField(_subFolder);
            if (GUILayout.Button("Refresh", GUILayout.Width(70f)))
                Refresh();
            EditorGUILayout.EndHorizontal();
            if (_location == StorageLocation.CustomPath)
                _customRoot = EditorGUILayout.TextField("Custom root", _customRoot);
            if (EditorGUI.EndChangeCheck())
            {
                SaveLocationPrefs();
                Refresh();
            }

            string folder = SaveFileCodec.ResolveFolder(_location, _subFolder, _customRoot);
            if (folder != null)
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.SelectableLabel(folder, GameCoreDashboardStyles.MutedLabel, GUILayout.Height(16f));
                using (new EditorGUI.DisabledScope(!Directory.Exists(folder)))
                {
                    if (GUILayout.Button("Open folder", EditorStyles.miniButton, GUILayout.Width(84f)))
                        OpenFolder(folder);
                }
                EditorGUILayout.EndHorizontal();
            }

            if (_entries.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    folder != null && !Directory.Exists(folder)
                        ? "This folder does not exist yet. It is created the first time the game saves."
                        : "No saves here.",
                    MessageType.Info);
            }
            else
            {
                _listScroll = EditorGUILayout.BeginScrollView(_listScroll, GUILayout.MaxHeight(170f));
                for (int i = 0; i < _entries.Count; i++)
                    DrawEntryRow(_entries[i]);
                EditorGUILayout.EndScrollView();
            }

            GameCoreDashboardStyles.EndCard();
        }

        private void DrawEntryRow(Entry entry)
        {
            bool isSelected = _selected != null && _selected.Key == entry.Key;
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Toggle(isSelected, entry.Key, EditorStyles.radioButton, GUILayout.MinWidth(160f)) && !isSelected)
                Select(entry);
            if (entry.Kind != "save")
                GameCoreDashboardStyles.DrawStatusPill(entry.Kind.ToUpperInvariant(), new Color(0.76f, 0.50f, 0.12f));
            GUILayout.FlexibleSpace();
            EditorGUILayout.LabelField(FormatSize(entry.Size), GameCoreDashboardStyles.MutedLabel, GUILayout.Width(70f));
            EditorGUILayout.LabelField(
                entry.Modified == default ? "" : entry.Modified.ToString("yyyy-MM-dd HH:mm"),
                GameCoreDashboardStyles.MutedLabel, GUILayout.Width(110f));
            EditorGUILayout.EndHorizontal();
        }

        // ---------------------------------------------------------------- content

        private void DrawContentCard()
        {
            GameCoreDashboardStyles.BeginCard("Content");

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Passphrase", GUILayout.Width(76f));
            EditorGUI.BeginChangeCheck();
            _passphrase = _showPassphrase ? EditorGUILayout.TextField(_passphrase) : EditorGUILayout.PasswordField(_passphrase);
            if (EditorGUI.EndChangeCheck())
                SessionState.SetString(PrefsPassphraseSession, _passphrase);
            _showPassphrase = GUILayout.Toggle(_showPassphrase, "Show", EditorStyles.miniButton, GUILayout.Width(44f));
            if (GUILayout.Button("From scene", EditorStyles.miniButton, GUILayout.Width(80f)))
            {
                string found = SaveFileCodec.FindScenePassphrase(out _sceneKeySource);
                if (found != null)
                {
                    _passphrase = found;
                    SessionState.SetString(PrefsPassphraseSession, _passphrase);
                    SetStatus("Passphrase taken from " + _sceneKeySource + ".", MessageType.Info);
                }
                else
                {
                    SetStatus("No passphrase is typed into GameCoreRoot / StorageInstallerBehaviour in the open scene. " +
                              "If the game uses an ISaveKeyProvider, enter that key here.", MessageType.Warning);
                }
            }
            if (GUILayout.Button("Decode", GUILayout.Width(64f)) && _selected != null)
                Select(_selected);
            EditorGUILayout.EndHorizontal();
            _assumeLegacyEncrypted = EditorGUILayout.ToggleLeft(
                "Treat files without a GCA header as encrypted (saves written before v0.8)", _assumeLegacyEncrypted);

            if (!string.IsNullOrEmpty(_status))
                EditorGUILayout.HelpBox(_status, _statusType);

            if (_selected == null)
            {
                EditorGUILayout.LabelField("Select a save above to read it.", GameCoreDashboardStyles.MutedLabel);
                GameCoreDashboardStyles.EndCard();
                return;
            }

            if (_content == null)
            {
                GameCoreDashboardStyles.EndCard();
                return;
            }

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(_selected.Key, EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            EditorGUILayout.LabelField(
                _content.DescribeLayers() + "   " + FormatSize(_content.RawLength) + " on disk, " + FormatSize(_content.DecodedLength) + " decoded",
                GameCoreDashboardStyles.MutedLabel, GUILayout.MinWidth(280f));
            EditorGUILayout.EndHorizontal();

            if (!_content.Ok)
            {
                EditorGUILayout.HelpBox(_content.Error, MessageType.Warning);
                GameCoreDashboardStyles.EndCard();
                return;
            }

            _textScroll = EditorGUILayout.BeginScrollView(_textScroll, GUILayout.MinHeight(200f), GUILayout.MaxHeight(420f));
            using (new EditorGUI.DisabledScope(_content.IsBinary))
                _editText = EditorGUILayout.TextArea(_editText ?? "", GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();

            bool dirty = !_content.IsBinary && _editText != _content.Text;
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(!dirty))
            {
                if (GUILayout.Button("Save changes", GUILayout.Width(110f)))
                    SaveEdits();
                if (GUILayout.Button("Revert", GUILayout.Width(70f)))
                {
                    _editText = _content.Text;
                    GUI.FocusControl(null);
                }
            }
            if (GUILayout.Button("Copy", GUILayout.Width(60f)))
                EditorGUIUtility.systemCopyBuffer = _editText ?? "";
            using (new EditorGUI.DisabledScope(_content.IsBinary))
            {
                if (GUILayout.Button("Export decoded…", GUILayout.Width(120f)))
                    ExportDecoded();
            }
            GUILayout.FlexibleSpace();
            using (new EditorGUI.DisabledScope(_selected.FullPath == null))
            {
                if (GUILayout.Button("Show in Explorer", GUILayout.Width(120f)))
                    EditorUtility.RevealInFinder(_selected.FullPath);
            }
            if (GUILayout.Button("Delete", GUILayout.Width(64f)))
                DeleteSelected();
            EditorGUILayout.EndHorizontal();

            if (Application.isPlaying)
                EditorGUILayout.LabelField(
                    "The game is running: it may overwrite this save on its next auto-save, and it will not reload a file you edit here until it loads again.",
                    GameCoreDashboardStyles.MutedLabel);

            GameCoreDashboardStyles.EndCard();
        }

        // ---------------------------------------------------------------- danger zone

        private void DrawDangerCard()
        {
            GameCoreDashboardStyles.BeginCard("Reset", "Each button asks for confirmation. Deleted saves cannot be restored.");
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(_entries.Count == 0))
            {
                if (GUILayout.Button("Delete all saves listed above"))
                    DeleteAllListed();
            }
            if (GUILayout.Button("Clear ALL PlayerPrefs of this project"))
            {
                if (EditorUtility.DisplayDialog("Clear PlayerPrefs",
                        "Delete every PlayerPrefs value of this project (not only GameCore saves)? This cannot be undone.",
                        "Delete all", "Cancel"))
                {
                    PlayerPrefs.DeleteAll();
                    PlayerPrefs.Save();
                    Refresh();
                    SetStatus("All PlayerPrefs of this project were deleted.", MessageType.Info);
                }
            }
            EditorGUILayout.EndHorizontal();
            GameCoreDashboardStyles.EndCard();
        }

        // ---------------------------------------------------------------- operations

        private void Refresh()
        {
            string previousKey = _selected?.Key;
            _entries.Clear();
            _selected = null;
            _content = null;

            try
            {
                if (_location == StorageLocation.PlayerPrefs)
                {
                    var backend = new PlayerPrefsBackend();
                    StorageOptions opt = PrefsOptions();
                    foreach (string key in backend.ListKeys(opt))
                    {
                        byte[] raw = backend.ReadBytes(key, opt);
                        _entries.Add(new Entry { Key = key, Size = raw?.Length ?? 0, Kind = "save" });
                    }
                }
                else
                {
                    string folder = SaveFileCodec.ResolveFolder(_location, _subFolder, _customRoot);
                    if (folder != null && Directory.Exists(folder))
                    {
                        foreach (string path in Directory.GetFiles(folder))
                        {
                            string name = Path.GetFileName(path);
                            if (name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                            var info = new FileInfo(path);
                            _entries.Add(new Entry
                            {
                                Key = name,
                                FullPath = path,
                                Size = info.Length,
                                Modified = info.LastWriteTime,
                                Kind = ClassifyFile(name)
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                SetStatus("Could not list saves: " + ex.Message, MessageType.Error);
            }

            _entries.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));

            if (previousKey != null)
            {
                Entry again = _entries.Find(e => e.Key == previousKey);
                if (again != null) Select(again);
            }
        }

        private static string ClassifyFile(string name)
        {
            if (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) return "backup";
            if (name.EndsWith(".corrupt", StringComparison.OrdinalIgnoreCase)) return "corrupt";
            if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return "temp";
            return "save";
        }

        private void Select(Entry entry)
        {
            _selected = entry;
            _content = null;
            _editText = null;
            _status = null;
            GUI.FocusControl(null);

            try
            {
                byte[] raw = ReadRaw(entry);
                _content = SaveFileCodec.Decode(raw, _passphrase, _assumeLegacyEncrypted);
                _editText = _content.Text;
            }
            catch (Exception ex)
            {
                SetStatus("Could not read '" + entry.Key + "': " + ex.Message, MessageType.Error);
            }
        }

        private byte[] ReadRaw(Entry entry)
        {
            return entry.FullPath != null
                ? File.ReadAllBytes(entry.FullPath)
                : new PlayerPrefsBackend().ReadBytes(entry.Key, PrefsOptions());
        }

        private void SaveEdits()
        {
            if (_selected == null || _content == null) return;

            if (_content.IsJson)
            {
                string jsonError = SaveFileCodec.ValidateJson(_editText);
                if (jsonError != null &&
                    !EditorUtility.DisplayDialog("Invalid JSON",
                        "The text is no longer valid JSON, so the game will fail to load it:\n\n" + jsonError,
                        "Save anyway", "Cancel"))
                    return;
            }

            try
            {
                byte[] bytes = SaveFileCodec.Encode(_editText, _content.Encrypted, _content.Compressed, _passphrase);
                if (_selected.FullPath != null)
                {
                    // Keep the previous version next to the file, the same way the runtime backend does.
                    if (_selected.Kind == "save")
                        File.Copy(_selected.FullPath, _selected.FullPath + ".bak", overwrite: true);
                    File.WriteAllBytes(_selected.FullPath, bytes);
                }
                else
                {
                    new PlayerPrefsBackend().WriteBytes(_selected.Key, bytes, PrefsOptions());
                }

                string key = _selected.Key;
                Refresh();
                Entry again = _entries.Find(e => e.Key == key);
                if (again != null) Select(again);
                SetStatus("Saved '" + key + "'." + (again != null && again.FullPath != null ? " The previous version is in " + key + ".bak." : ""), MessageType.Info);
            }
            catch (Exception ex)
            {
                SetStatus("Save failed: " + ex.Message, MessageType.Error);
            }
        }

        private void ExportDecoded()
        {
            string name = Path.GetFileNameWithoutExtension(_selected.Key) + (_content.IsJson ? ".json" : ".txt");
            string path = EditorUtility.SaveFilePanel("Export decoded save", "", name, _content.IsJson ? "json" : "txt");
            if (string.IsNullOrEmpty(path)) return;
            File.WriteAllText(path, _editText ?? "");
            SetStatus("Exported to " + path + " (not encrypted).", MessageType.Info);
        }

        private void DeleteSelected()
        {
            if (_selected == null) return;
            if (!EditorUtility.DisplayDialog("Delete save", "Delete '" + _selected.Key + "'? This cannot be undone.", "Delete", "Cancel"))
                return;

            try
            {
                if (_selected.FullPath != null) File.Delete(_selected.FullPath);
                else new PlayerPrefsBackend().Delete(_selected.Key, PrefsOptions());
                string key = _selected.Key;
                Refresh();
                SetStatus("Deleted '" + key + "'.", MessageType.Info);
            }
            catch (Exception ex)
            {
                SetStatus("Delete failed: " + ex.Message, MessageType.Error);
            }
        }

        private void DeleteAllListed()
        {
            string where = _location == StorageLocation.PlayerPrefs
                ? "PlayerPrefs / \"" + _subFolder + "\""
                : SaveFileCodec.ResolveFolder(_location, _subFolder, _customRoot);
            if (!EditorUtility.DisplayDialog("Delete all saves",
                    "Delete the " + _entries.Count + " item(s) listed in:\n" + where + "\n\nBackups (.bak) are deleted too. This cannot be undone.",
                    "Delete all", "Cancel"))
                return;

            int deleted = 0;
            try
            {
                var backend = new PlayerPrefsBackend();
                StorageOptions opt = PrefsOptions();
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (_entries[i].FullPath != null) File.Delete(_entries[i].FullPath);
                    else backend.Delete(_entries[i].Key, opt);
                    deleted++;
                }
            }
            catch (Exception ex)
            {
                SetStatus("Stopped after " + deleted + " item(s): " + ex.Message, MessageType.Error);
                Refresh();
                return;
            }

            Refresh();
            SetStatus("Deleted " + deleted + " item(s).", MessageType.Info);
        }

        private StorageOptions PrefsOptions() => new StorageOptions { Location = StorageLocation.PlayerPrefs, SubFolder = _subFolder };

        private void SaveLocationPrefs()
        {
            EditorPrefs.SetInt(PrefsLocation, (int)_location);
            EditorPrefs.SetString(PrefsSubFolder, _subFolder ?? "");
            EditorPrefs.SetString(PrefsCustomRoot, _customRoot ?? "");
        }

        private void SetStatus(string message, MessageType type)
        {
            _status = message;
            _statusType = type;
        }

        private static void OpenFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return;
            if (!Directory.Exists(folder))
            {
                // Open the closest existing parent rather than creating folders the game has not asked for.
                string parent = folder;
                while (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                    parent = Path.GetDirectoryName(parent);
                folder = parent;
            }
            if (!string.IsNullOrEmpty(folder))
                EditorUtility.OpenWithDefaultApp(folder);
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024f).ToString("0.0") + " KB";
            return (bytes / (1024f * 1024f)).ToString("0.00") + " MB";
        }

        // ---------------------------------------------------------------- menu shortcuts

        [MenuItem("GameCore/Storage/Save Data Browser", false, 20)]
        private static void OpenTab() => GameCoreDashboardWindow.Open("core.storage");

        [MenuItem("GameCore/Storage/Open Persistent Data Folder", false, 40)]
        private static void OpenPersistent() => OpenFolder(Application.persistentDataPath);

        [MenuItem("GameCore/Storage/Open Default Saves Folder", false, 41)]
        private static void OpenSaves() => OpenFolder(Path.Combine(Application.persistentDataPath, "Saves"));

        [MenuItem("GameCore/Storage/Open Temporary Cache Folder", false, 42)]
        private static void OpenCache() => OpenFolder(Application.temporaryCachePath);

        [MenuItem("GameCore/Storage/Open StreamingAssets Folder", false, 43)]
        private static void OpenStreaming() => OpenFolder(Application.streamingAssetsPath);
    }
}
#endif
