#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GameCore.Abstractions;
using GameCore.Editor.Storage;
using GameCore.Kernel;
using GameCore.Storage;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// Save data browser and editor: pick a storage location, browse its files (or PlayerPrefs keys), decode a save
    /// (AES + GZip are detected from the bytes), edit it as text and write it back with the same layers.
    /// The GUI-free logic lives in <see cref="SaveBrowserLogic"/> and <see cref="SaveFileCodec"/>.
    /// </summary>
    public sealed class StorageDashboardTab : IGameCoreDashboardTab, IGameCoreFillTab
    {
        private const string K = "GameCore.Storage.";
        private const string AudioSettingsKey = "audio_settings"; // AudioService saves it with StorageOptions.Prefs()
        private const int MaxHeaderReads = 500;

        private static readonly string[] FilterLabels = { "All", "Json", "Xml", "Dat (encrypted, compressed)", "Other" };

        private enum SortColumn { Name, Size, Modified }
        private enum KeySource { None, RunningGame, Typed, Scene, RuntimeProvider }

        private sealed class Entry
        {
            public string Name;
            public string Path;            // null for PlayerPrefs entries
            public string PrefsSubFolder;  // PlayerPrefs entries only
            public string Note;
            public long Size;
            public DateTime Modified;
            public SaveFileKind Kind;
            public SaveFileLayers Layers;
            public bool HasBackup;
            public bool IsPrefs => Path == null;
            public string Id => IsPrefs ? "prefs:" + PrefsSubFolder + "/" + Name : Path;
        }

        // ---- browser state
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly List<Entry> _visible = new List<Entry>();
        private readonly List<string> _chips = new List<string>();
        private readonly SplitState _split = new SplitState(340f) { MinLeft = 290f, MinRight = 300f };
        private StorageLocation _location = StorageLocation.PersistentData;
        private string _subFolder = "Saves";
        private string _customRoot = "";
        private SaveFileFilter _filter;
        private string _search = "";
        private bool _autoReload = true;
        private SortColumn _sortColumn = SortColumn.Name;
        private bool _sortAscending = true;
        private string _folder;
        private bool _folderExists;
        private DateTime _folderWriteUtc;
        private bool _visibleDirty;
        private long _visibleBytes;
        private int _corruptCount;
        private Vector2 _listScroll;
        private float _listViewHeight = 200f;
        private float _savedSplit;
        private bool _hasSceneConfig;
        private SceneStorageConfig _sceneConfig;

        // ---- detail state
        private Entry _selected;
        private byte[] _raw;
        private bool _rawHasAesHeader;
        private SaveFileContent _content;
        private string _loadedText;
        private string _editText;
        private string _hexText;
        private string _loadError;
        private bool _tooLarge;
        private bool _forceLarge;
        private bool _legacy;
        private bool _viewRaw;
        private KeySource _keySource;
        private string _activeKey;
        private string _passphrase = "";
        private bool _showPassphrase;
        private DateTime _loadedWriteUtc;
        private bool _changedOnDisk;
        private bool _missingOnDisk;
        private Vector2 _textScroll;
        private string _find = "";
        private string _matchText;
        private string _matchQuery;
        private List<int> _matches = new List<int>();
        private int _matchIndex = -1;

        // ---- host state
        private string _status = "";
        private MessageType _statusType = MessageType.None;
        private Action _repaint;
        private bool _disposed;
        private double _lastPoll;
        private double _lastScenePoll;
        private static GUIContent s_TextIcon;
        private static GUIContent s_FileIcon;

        public string Id => "core.storage";
        public string Title => "Storage (Save Data)";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 20;
        public string BadgeText => _corruptCount > 0 ? "WARN " + _corruptCount : (_entries.Count > 0 ? _entries.Count.ToString() : "");

        private bool IsDirty => _content != null && _content.Ok && !_content.IsBinary && _editText != _loadedText;

        public void OnEnable()
        {
            _disposed = false;
            bool firstOpen = !EditorPrefs.HasKey(K + "Location");
            _location = (StorageLocation)EditorPrefs.GetInt(K + "Location", (int)StorageLocation.PersistentData);
            _subFolder = EditorPrefs.GetString(K + "SubFolder", "Saves");
            _customRoot = EditorPrefs.GetString(K + "CustomRoot", "");
            _filter = (SaveFileFilter)Mathf.Clamp(EditorPrefs.GetInt(K + "Filter", 0), 0, FilterLabels.Length - 1);
            _autoReload = EditorPrefs.GetBool(K + "AutoReload", true);
            _sortColumn = (SortColumn)Mathf.Clamp(EditorPrefs.GetInt(K + "SortColumn", 0), 0, 2);
            _sortAscending = EditorPrefs.GetBool(K + "SortAscending", true);
            _split.LeftWidth = _savedSplit = EditorPrefs.GetFloat(K + "Split", 340f);
            // The passphrase is kept for this editor session only; it is never written to disk by this tool.
            _passphrase = SessionState.GetString(K + "Passphrase", "");

            RefreshSceneConfig();
            if (firstOpen && _hasSceneConfig)
            {
                _location = _sceneConfig.Location;
                _subFolder = _sceneConfig.SubFolder ?? "";
                SaveLocationPrefs();
            }

            Refresh();

            // The remembered folder is gone (other project, cleared saves) but the scene's save folder is there: show that one.
            if (_location != StorageLocation.PlayerPrefs && !_folderExists && _hasSceneConfig)
            {
                string sceneFolder = SaveFileCodec.ResolveFolder(_sceneConfig.Location, _sceneConfig.SubFolder, _customRoot);
                if (_sceneConfig.Location == StorageLocation.PlayerPrefs || (sceneFolder != null && Directory.Exists(sceneFolder)))
                {
                    _location = _sceneConfig.Location;
                    _subFolder = _sceneConfig.SubFolder ?? "";
                    SaveLocationPrefs();
                    Refresh();
                }
            }

            string lastId = SessionState.GetString(K + "Selected", "");
            Entry last = string.IsNullOrEmpty(lastId) ? null : FindById(lastId);
            if (last != null)
            {
                _selected = last;
                LoadSelected();
                _status = "";
            }
        }

        public void OnDisable()
        {
            _disposed = true; // pending delayCall actions check this flag
            _repaint = null;
            _raw = null;
            _content = null;
            _loadedText = _editText = _hexText = _matchText = null;
        }

        public void OnInspectorUpdate()
        {
            if (_disposed) return;
            double now = EditorApplication.timeSinceStartup;
            if (now - _lastPoll < 1.0) return;
            _lastPoll = now;
            bool repaint = false;

            if (now - _lastScenePoll > 2.5)
            {
                _lastScenePoll = now;
                bool had = _hasSceneConfig;
                SceneStorageConfig old = _sceneConfig;
                RefreshSceneConfig();
                repaint |= had != _hasSceneConfig || old.Encrypt != _sceneConfig.Encrypt || old.Compress != _sceneConfig.Compress ||
                           old.Location != _sceneConfig.Location || old.SubFolder != _sceneConfig.SubFolder;
            }

            try
            {
                if (_selected != null && !_selected.IsPrefs)
                {
                    var info = new FileInfo(_selected.Path);
                    if (!info.Exists)
                    {
                        if (IsDirty)
                        {
                            repaint |= !_missingOnDisk;
                            _missingOnDisk = true;
                        }
                        else
                        {
                            string name = _selected.Name;
                            Refresh();
                            SetStatus("'" + name + "' was deleted on disk.", MessageType.Warning);
                            repaint = true;
                        }
                    }
                    else if (_loadedWriteUtc != default && info.LastWriteTimeUtc != _loadedWriteUtc)
                    {
                        if (_autoReload && !IsDirty)
                        {
                            LoadSelected();
                            if (_loadError == null) SetStatus("Reloaded '" + _selected.Name + "' (changed on disk).", MessageType.Info);
                            repaint = true;
                        }
                        else
                        {
                            repaint |= !_changedOnDisk;
                            _changedOnDisk = true;
                        }
                    }
                }

                if (_autoReload && _location != StorageLocation.PlayerPrefs && _folder != null)
                {
                    bool exists = Directory.Exists(_folder);
                    if (exists != _folderExists || (exists && Directory.GetLastWriteTimeUtc(_folder) != _folderWriteUtc))
                    {
                        Refresh();
                        repaint = true;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // The file is being written right now; the next poll sees the result.
            }

            if (repaint) _repaint?.Invoke();
        }

        // ================================================================ GUI

        public void OnGUI()
        {
            _repaint = GameCoreEditorUI.RepaintHost ?? _repaint;
            if (_visibleDirty && Event.current.type == EventType.Layout) RebuildVisible();

            float pane = GameCoreEditorUI.PaneWidth;
            DrawToolbar(pane < 700f);

            GameCoreEditorUI.BeginSplit(_split, pane);
            DrawLeftPane(pane < 700f);
            GameCoreEditorUI.SplitDivider(_split);
            DrawRightPane(pane - _split.LeftWidth - 1f);
            GameCoreEditorUI.EndSplit();

            if (!_split.Dragging && Mathf.Abs(_split.LeftWidth - _savedSplit) > 0.5f)
            {
                _savedSplit = _split.LeftWidth;
                EditorPrefs.SetFloat(K + "Split", _savedSplit);
            }

            string unit = _location == StorageLocation.PlayerPrefs ? " keys, " : " files, ";
            string count = _visible.Count == _entries.Count ? _entries.Count.ToString() : _visible.Count + " of " + _entries.Count;
            GameCoreEditorUI.StatusBar(_status, count + unit + GameCoreEditorUI.FormatSize(_visibleBytes), _statusType);
        }

        private void DrawToolbar(bool narrow)
        {
            GameCoreEditorUI.BeginToolbar();
            var filter = (SaveFileFilter)EditorGUILayout.Popup((int)_filter, FilterLabels, EditorStyles.toolbarPopup, GUILayout.Width(narrow ? 90f : 190f));
            if (filter != _filter)
            {
                _filter = filter;
                EditorPrefs.SetInt(K + "Filter", (int)_filter);
                MarkVisibleDirty();
            }

            string search = GameCoreEditorUI.SearchField(_search, 70f);
            if (search != _search)
            {
                _search = search;
                MarkVisibleDirty();
            }

            GUILayout.Space(4f);
            if (!_hasSceneConfig) GameCoreDashboardStyles.DrawStatusPill(narrow ? "NO SCENE" : "NO SCENE CONFIG", GameCoreEditorUI.Neutral);
            else if (_sceneConfig.Encrypt) GameCoreDashboardStyles.DrawStatusPill(narrow ? "ENCRYPTED" : "SCENE: ENCRYPTED", GameCoreEditorUI.Good);
            else GameCoreDashboardStyles.DrawStatusPill(narrow ? "PLAIN" : "SCENE: NOT ENCRYPTED", GameCoreEditorUI.Neutral);
            GUILayout.Space(4f);

            bool auto = GameCoreEditorUI.ToolbarToggle(_autoReload, "Auto reload", 0f,
                "Reload the selected save and the file list when they change on disk (checked about once per second).");
            if (auto != _autoReload)
            {
                _autoReload = auto;
                EditorPrefs.SetBool(K + "AutoReload", auto);
            }
            if (GameCoreEditorUI.ToolbarButton("Refresh", 0f, "List the files again and reload the selected save (unsaved edits are kept)."))
                Defer(() =>
                {
                    Refresh();
                    SetStatus("Refreshed.", MessageType.None);
                });
            GameCoreEditorUI.EndToolbar();
        }

        // ---------------------------------------------------------------- left pane

        private void DrawLeftPane(bool narrow)
        {
            bool prefs = _location == StorageLocation.PlayerPrefs;
            GUILayout.Space(3f);

            Rect row = LabeledLine("Location");
            var location = (StorageLocation)EditorGUI.EnumPopup(row, _location);
            if (location != _location) Defer(() => ChangeLocation(location, _subFolder, _customRoot));

            row = LabeledLine("Sub folder");
            Rect clear = GameCoreEditorUI.TakeRight(ref row, 22f);
            string sub = EditorGUI.DelayedTextField(row, _subFolder ?? "");
            if (GUI.Button(clear, new GUIContent("✕", "Clear: browse the location root."), EditorStyles.miniButton)) sub = "";
            if (sub != (_subFolder ?? "")) Defer(() => ChangeLocation(_location, sub, _customRoot));

            if (_location == StorageLocation.CustomPath)
            {
                row = LabeledLine("Path");
                Rect pick = GameCoreEditorUI.TakeRight(ref row, 26f);
                string custom = EditorGUI.DelayedTextField(row, _customRoot ?? "");
                if (custom != (_customRoot ?? "")) Defer(() => ChangeLocation(_location, _subFolder, custom));
                if (GUI.Button(pick, new GUIContent("…", "Pick the custom root folder."), EditorStyles.miniButton))
                    Defer(() =>
                    {
                        string picked = EditorUtility.OpenFolderPanel("Custom save root folder", SaveBrowserLogic.NearestExistingFolder(_customRoot) ?? "", "");
                        if (!string.IsNullOrEmpty(picked)) ChangeLocation(_location, _subFolder, picked);
                    });
            }

            // Resolved path: shortened from the left so the folder that matters stays readable; full path in the tooltip.
            string shown = prefs ? PlayerPrefsHint() : (_folder ?? "(invalid path)");
            row = PaddedLine(18f);
            GUI.Label(row, new GUIContent(SaveBrowserLogic.ShortenPathLeft(shown, text => GameCoreEditorUI.RowLabelMuted.CalcSize(new GUIContent(text)).x, row.width), shown),
                GameCoreEditorUI.RowLabelMuted);

            row = PaddedLine(20f);
            Rect open = GameCoreEditorUI.TakeLeft(ref row, 52f);
            row.xMin += 3f;
            Rect copy = GameCoreEditorUI.TakeLeft(ref row, 74f);
            row.xMin += 6f;
            using (new EditorGUI.DisabledScope(prefs || _folder == null))
            {
                if (GUI.Button(open, new GUIContent("Open", prefs ? "PlayerPrefs is not a folder." : "Show this folder in the file browser."), EditorStyles.miniButton))
                {
                    string opened = StorageEditorMenu.OpenFolder(_folder);
                    if (opened == null) SetStatus("No part of this path exists.", MessageType.Warning);
                    else if (!_folderExists) SetStatus("The folder does not exist yet; opened " + opened, MessageType.None);
                }
            }
            if (GUI.Button(copy, new GUIContent("Copy path", "Copy the full path to the clipboard."), EditorStyles.miniButton))
            {
                EditorGUIUtility.systemCopyBuffer = shown;
                SetStatus("Path copied.", MessageType.None);
            }
            if (!prefs && !_folderExists)
            {
                GUI.Label(row, new GUIContent("", "This folder is created the first time the game saves here."));
                GameCoreEditorUI.Pill(row, "NOT CREATED YET", GameCoreEditorUI.Warn);
            }

            // What the open scene saves to, with one click to browse it.
            if (_hasSceneConfig)
            {
                bool same = _location == _sceneConfig.Location && string.Equals(_subFolder ?? "", _sceneConfig.SubFolder ?? "", StringComparison.OrdinalIgnoreCase);
                GUILayout.Space(3f);
                Rect box = PaddedLine(40f);
                if (Event.current.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(box, EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.05f) : new Color(0f, 0f, 0f, 0.06f));
                    EditorGUI.DrawRect(new Rect(box.x, box.y, 2f, box.height), same ? GameCoreEditorUI.Good : GameCoreEditorUI.Accent);
                }
                box = GameCoreEditorUI.Inset(box, 6f, 3f);
                Rect button = GameCoreEditorUI.TakeRight(ref box, 62f);
                var top = new Rect(box.x, box.y, box.width, 16f);
                var bottom = new Rect(box.x, box.y + 17f, box.width, 17f);

                string target = _sceneConfig.Location + " / " + (string.IsNullOrEmpty(_sceneConfig.SubFolder) ? "(root)" : _sceneConfig.SubFolder);
                string tooltip = "The " + _sceneConfig.Source + " in the open scene saves to " + target + ".";
                // Line 1: caption + layer tags. Line 2: the folder, with the whole line to itself so it is not cut short.
                string caption = same ? "This scene's saves" : "This scene saves to";
                Rect captionRect = GameCoreEditorUI.TakeLeft(ref top, GameCoreEditorUI.RowLabelMuted.CalcSize(new GUIContent(caption)).x + 6f);
                GUI.Label(captionRect, new GUIContent(caption, tooltip), GameCoreEditorUI.RowLabelMuted);
                if (_sceneConfig.Encrypt)
                {
                    GameCoreEditorUI.Pill(top, "AES", GameCoreEditorUI.Accent);
                    top.xMin += GameCoreEditorUI.PillWidth("AES");
                }
                if (_sceneConfig.Compress) GameCoreEditorUI.Pill(top, "GZIP", GameCoreEditorUI.Neutral);
                GUI.Label(bottom, new GUIContent(target, tooltip), EditorStyles.boldLabel);

                using (new EditorGUI.DisabledScope(same))
                {
                    var buttonRect = new Rect(button.x + 4f, button.y + 7f, button.width - 4f, 20f);
                    if (GUI.Button(buttonRect, new GUIContent(same ? "Shown" : "Browse", same ? "Already browsing the scene's save folder." : "Show the folder this scene saves to."), EditorStyles.miniButton))
                    {
                        SceneStorageConfig cfg = _sceneConfig;
                        Defer(() => ChangeLocation(cfg.Location, cfg.SubFolder, _customRoot));
                    }
                }
                GUILayout.Space(3f);
            }

            DrawChips(_split.LeftWidth - 8f);
            GUILayout.Space(2f);

            // Header
            bool showModified = !prefs && !narrow && _split.LeftWidth >= 300f;
            Rect header = GameCoreEditorUI.HeaderRow();
            if (showModified && GameCoreEditorUI.SortHeader(GameCoreEditorUI.TakeRight(ref header, 72f), "Modified", _sortColumn == SortColumn.Modified, _sortAscending, true))
                SetSort(SortColumn.Modified);
            if (GameCoreEditorUI.SortHeader(GameCoreEditorUI.TakeRight(ref header, 64f), "Size", _sortColumn == SortColumn.Size, _sortAscending, true))
                SetSort(SortColumn.Size);
            GameCoreEditorUI.TakeLeft(ref header, 20f);
            if (GameCoreEditorUI.SortHeader(header, prefs ? "Key" : "Name", _sortColumn == SortColumn.Name, _sortAscending))
                SetSort(SortColumn.Name);

            HandleListKeys();

            if (_visible.Count == 0)
            {
                GameCoreEditorUI.EmptyStateFill(EmptyListMessage(prefs));
            }
            else
            {
                _listScroll = EditorGUILayout.BeginScrollView(_listScroll, GUILayout.ExpandHeight(true));
                for (int i = 0; i < _visible.Count; i++)
                    DrawRow(i, _visible[i], showModified);
                EditorGUILayout.EndScrollView();
                if (Event.current.type == EventType.Repaint)
                    _listViewHeight = GUILayoutUtility.GetLastRect().height;
            }

            // Footer
            GameCoreEditorUI.HorizontalLine();
            row = PaddedLine(22f);
            Rect left = GameCoreEditorUI.TakeLeft(ref row, Mathf.Floor(row.width * 0.44f));
            row.xMin += 4f;
            using (new EditorGUI.DisabledScope(_visible.Count == 0))
            {
                if (GUI.Button(left, new GUIContent("Delete all listed…", "Delete the " + _visible.Count + " item(s) currently in the list (asks first)."), EditorStyles.miniButton))
                    Defer(DeleteAllListed);
            }
            if (GUI.Button(row, new GUIContent("Delete ALL PlayerPrefs…", "Wipe every PlayerPrefs value of this project, not only GameCore saves (asks first)."), EditorStyles.miniButton))
                Defer(DeleteAllPlayerPrefs);
            GUILayout.Space(2f);
        }

        private void DrawChips(float width)
        {
            if (_chips.Count == 0) return;
            GUIStyle style = EditorStyles.miniButton;
            const int maxRows = 3;

            // Same flow in the Layout and Repaint passes, so the reserved height always matches.
            float x = 0f;
            int rows = 1;
            for (int i = 0; i < _chips.Count; i++)
            {
                float w = Mathf.Min(width, style.CalcSize(new GUIContent(ChipLabel(_chips[i]))).x + 4f);
                if (x > 0f && x + w > width) { rows++; x = 0f; }
                x += w + 2f;
            }
            rows = Mathf.Min(rows, maxRows);

            Rect area = GUILayoutUtility.GetRect(10f, rows * 20f, GUILayout.ExpandWidth(true));
            x = 0f;
            int rowIndex = 0;
            for (int i = 0; i < _chips.Count; i++)
            {
                string chip = _chips[i];
                float w = Mathf.Min(width, style.CalcSize(new GUIContent(ChipLabel(chip))).x + 4f);
                if (x > 0f && x + w > width) { rowIndex++; x = 0f; }
                if (rowIndex >= maxRows) break;
                var rect = new Rect(area.x + 4f + x, area.y + rowIndex * 20f + 1f, w, 18f);
                bool active = string.Equals(chip, _subFolder ?? "", StringComparison.OrdinalIgnoreCase);
                if (GUI.Toggle(rect, active, new GUIContent(ChipLabel(chip), "Browse this sub folder."), style) && !active)
                    Defer(() => ChangeLocation(_location, chip, _customRoot));
                x += w + 2f;
            }
        }

        private static string ChipLabel(string chip) => chip.Length == 0 ? "(root)" : chip;

        private void DrawRow(int index, Entry entry, bool showModified)
        {
            bool selected = _selected != null && _selected.Id == entry.Id;
            Rect row = GameCoreEditorUI.Row(index, selected, out bool clicked);
            if (clicked) Defer(() => TrySelect(entry, false));
            if (GameCoreEditorUI.RowContextClick(row)) ShowContextMenu(entry);
            if (Event.current.type != EventType.Repaint) return;

            Rect icon = GameCoreEditorUI.TakeLeft(ref row, 20f);
            GUIContent iconContent = IconFor(entry);
            if (iconContent.image != null) GUI.DrawTexture(new Rect(icon.x + 3f, icon.y + 3f, 16f, 16f), iconContent.image, ScaleMode.ScaleToFit);

            if (showModified)
                GUI.Label(GameCoreEditorUI.TakeRight(ref row, 72f),
                    new GUIContent(GameCoreEditorUI.FormatAge(entry.Modified), entry.Modified.ToString("yyyy-MM-dd HH:mm:ss")), GameCoreEditorUI.RowLabelRight);
            GUI.Label(GameCoreEditorUI.TakeRight(ref row, 64f), GameCoreEditorUI.FormatSize(entry.Size), GameCoreEditorUI.RowLabelRight);

            if ((entry.Layers & SaveFileLayers.Aes) != 0) RowPill(ref row, "AES", GameCoreEditorUI.Accent);
            if ((entry.Layers & SaveFileLayers.GZip) != 0) RowPill(ref row, "GZIP", GameCoreEditorUI.Neutral);
            if (entry.Kind == SaveFileKind.Backup) RowPill(ref row, "BACKUP", GameCoreEditorUI.Neutral);
            else if (entry.Kind == SaveFileKind.Corrupt) RowPill(ref row, "CORRUPT", GameCoreEditorUI.Bad);
            else if (entry.Kind == SaveFileKind.Temp) RowPill(ref row, "TEMP", GameCoreEditorUI.Warn);

            string tip = entry.IsPrefs ? (entry.Note ?? "PlayerPrefs key \"" + PrefsKeyOf(entry) + "\"") : entry.Path;
            GUI.Label(row, new GUIContent(entry.Name, tip), GameCoreEditorUI.RowLabel);
        }

        private static void RowPill(ref Rect row, string text, Color color)
        {
            float width = GameCoreEditorUI.PillWidth(text);
            if (row.width - width < 70f) return; // keep the name readable in a narrow pane
            GameCoreEditorUI.Pill(GameCoreEditorUI.TakeRight(ref row, width), text, color);
        }

        private static GUIContent IconFor(Entry entry)
        {
            if (s_TextIcon == null) s_TextIcon = GameCoreEditorUI.Icon("TextAsset Icon");
            if (s_FileIcon == null) s_FileIcon = GameCoreEditorUI.Icon("DefaultAsset Icon");
            bool plain = entry.Layers == SaveFileLayers.None && entry.Kind == SaveFileKind.Save;
            return plain ? s_TextIcon : s_FileIcon;
        }

        private void HandleListKeys()
        {
            Event e = Event.current;
            if (e.type != EventType.KeyDown || GUIUtility.keyboardControl != 0 || _visible.Count == 0) return;

            if (e.keyCode == KeyCode.UpArrow || e.keyCode == KeyCode.DownArrow)
            {
                int index = _selected == null ? -1 : _visible.FindIndex(v => v.Id == _selected.Id);
                int next = index < 0 ? 0 : Mathf.Clamp(index + (e.keyCode == KeyCode.DownArrow ? 1 : -1), 0, _visible.Count - 1);
                if (next != index)
                {
                    Entry target = _visible[next];
                    Defer(() => TrySelect(target, true));
                }
                e.Use();
            }
            else if (e.keyCode == KeyCode.Delete && _selected != null)
            {
                Entry target = _selected;
                Defer(() => DeleteEntry(target));
                e.Use();
            }
        }

        private void ShowContextMenu(Entry entry)
        {
            var menu = new GenericMenu();
            if (!entry.IsPrefs)
            {
                menu.AddItem(new GUIContent("Reveal"), false, () => EditorUtility.RevealInFinder(entry.Path));
                menu.AddItem(new GUIContent("Copy path"), false, () => EditorGUIUtility.systemCopyBuffer = entry.Path);
                menu.AddSeparator("");
                if (entry.Kind == SaveFileKind.Save) menu.AddItem(new GUIContent("Duplicate as backup"), false, () => Defer(() => DuplicateAsBackup(entry)));
                else menu.AddDisabledItem(new GUIContent("Duplicate as backup"));
                if (entry.HasBackup) menu.AddItem(new GUIContent("Restore from .bak"), false, () => Defer(() => RestoreBackup(entry.Path + ".bak", entry.Path)));
                else if (entry.Kind == SaveFileKind.Backup)
                    menu.AddItem(new GUIContent("Restore this backup over '" + SaveBrowserLogic.GetPrimaryFileName(entry.Name) + "'"), false,
                        () => Defer(() => RestoreBackup(entry.Path, entry.Path.Substring(0, entry.Path.Length - 4))));
                else menu.AddDisabledItem(new GUIContent("Restore from .bak"));
                menu.AddSeparator("");
            }
            else
            {
                menu.AddItem(new GUIContent("Copy key"), false, () => EditorGUIUtility.systemCopyBuffer = PrefsKeyOf(entry));
                menu.AddSeparator("");
            }
            menu.AddItem(new GUIContent("Delete…"), false, () => Defer(() => DeleteEntry(entry)));
            menu.ShowAsContext();
        }

        private string EmptyListMessage(bool prefs)
        {
            if (_entries.Count > 0)
                return "No item matches the filter or the search.\n" + _entries.Count + " hidden. Set the filter to \"All\" and clear the search box.";
            if (prefs)
                return "No GameCore saves in PlayerPrefs" + (string.IsNullOrWhiteSpace(_subFolder) ? "" : " under \"" + _subFolder + "\"") +
                       ".\nOnly keys written through the Storage module (StorageOptions.Prefs()) can be listed.";
            if (_folder == null) return "This path is not valid. Check the sub folder and the custom path.";
            if (!_folderExists) return "This folder does not exist yet.\nIt is created the first time the game saves here. Pick another sub folder above, or run the game once.";
            return "This folder is empty.\nSaves appear here after the game writes them.";
        }

        // ---------------------------------------------------------------- right pane

        private void DrawRightPane(float width)
        {
            if (_selected == null)
            {
                GameCoreEditorUI.EmptyStateFill(_entries.Count == 0
                    ? "Nothing to show yet.\nChoose a location that contains saves on the left."
                    : "Select a save on the left to read or edit it.\nUp / Down move the selection, Delete removes the file, right-click for more.");
                return;
            }

            DrawDetailHeader(width);
            GameCoreEditorUI.HorizontalLine();

            if (_tooLarge)
            {
                GUILayout.FlexibleSpace();
                GUILayout.Label("'" + _selected.Name + "' is " + GameCoreEditorUI.FormatSize(_selected.Size) + ".\nFiles over " +
                                GameCoreEditorUI.FormatSize(SaveBrowserLogic.LargeFileBytes) + " are not loaded automatically, because a text area of that size makes the editor slow.",
                    GameCoreEditorUI.EmptyState, GUILayout.ExpandWidth(true));
                EditorGUILayout.BeginHorizontal();
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Load anyway", GUILayout.Width(110f)))
                    Defer(() =>
                    {
                        _forceLarge = true;
                        LoadSelected();
                    });
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
                GUILayout.FlexibleSpace();
                return;
            }

            if (_content == null)
            {
                GameCoreEditorUI.EmptyStateFill((_loadError ?? "This save could not be read.") + "\nPress Refresh to try again.");
                return;
            }

            if (_content.Encrypted) DrawKeyRow();
            if (!_content.Ok && !_viewRaw)
                EditorGUILayout.HelpBox(_content.Error + (_content.Encrypted ? KeyHelp : ""), MessageType.Warning);

            bool editable = !_viewRaw && _content.Ok && !_content.IsBinary;
            DrawViewToolbar(editable);

            if (_viewRaw || _content.Ok)
            {
                string shown = _viewRaw ? (_hexText ?? "") : (_editText ?? "");
                _textScroll = EditorGUILayout.BeginScrollView(_textScroll, GUILayout.ExpandHeight(true));
                // Without word wrap the layout width is the longest line, so the scroll view scrolls both ways.
                string edited = EditorGUILayout.TextArea(shown, GameCoreEditorUI.CodeArea, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                if (editable && !ReferenceEquals(edited, shown)) _editText = edited; // read-only views discard typing
                EditorGUILayout.EndScrollView();
            }
            else
            {
                GUILayout.FlexibleSpace();
            }

            DrawActionButtons(width, editable);

            if (Application.isPlaying)
            {
                Rect note = PaddedLine(18f);
                const string text = "Play Mode: the running game may overwrite this file on its next save, and it will not re-read your edits until it loads the save again.";
                GUI.Label(note, new GUIContent(text, text), GameCoreEditorUI.RowLabelMuted);
            }
            GUILayout.Space(2f);
        }

        private const string KeyHelp =
            "\n\nThree ways to supply the key:\n" +
            "1. Type the passphrase above and press Decode (it is kept for this editor session only).\n" +
            "2. Press \"From scene\" when the passphrase is typed into GameCoreRoot or StorageInstallerBehaviour in the open scene.\n" +
            "3. When the game builds its key in code (ISaveKeyProvider, GameCoreRoot.RuntimeSaveKeyProvider): enter Play Mode once and " +
            "select the file again. The running game then decodes it for this tool.";

        private void DrawDetailHeader(float width)
        {
            Rect row = GUILayoutUtility.GetRect(10f, 24f, GUILayout.ExpandWidth(true));
            row = new Rect(row.x + 6f, row.y, row.width - 12f, row.height);
            if (_changedOnDisk || _missingOnDisk)
            {
                if (!_missingOnDisk)
                {
                    Rect reload = GameCoreEditorUI.TakeRight(ref row, 56f);
                    if (GUI.Button(new Rect(reload.x + 2f, reload.y + 3f, reload.width - 2f, 18f), new GUIContent("Reload", "Load the version that is on disk now."), EditorStyles.miniButton))
                        Defer(ReloadFromDisk);
                }
                string text = _missingOnDisk ? "deleted on disk" : "changed on disk";
                GameCoreEditorUI.Pill(GameCoreEditorUI.TakeRight(ref row, GameCoreEditorUI.PillWidth(text)), text, GameCoreEditorUI.Warn);
            }
            if (IsDirty) GameCoreEditorUI.Pill(GameCoreEditorUI.TakeRight(ref row, GameCoreEditorUI.PillWidth("edited")), "edited", GameCoreEditorUI.Accent);
            if (_keySource != KeySource.None)
            {
                string text = KeySourceLabel(_keySource);
                GameCoreEditorUI.Pill(GameCoreEditorUI.TakeRight(ref row, GameCoreEditorUI.PillWidth(text)), text, GameCoreEditorUI.Good);
            }
            row.y += 3f;
            GUI.Label(row, new GUIContent(_selected.Name, _selected.IsPrefs ? "PlayerPrefs key \"" + PrefsKeyOf(_selected) + "\"" : _selected.Path), GameCoreEditorUI.Title);

            var info = new StringBuilder(96);
            if (_content != null) info.Append(_content.DescribeLayers()).Append("  ·  ");
            info.Append(GameCoreEditorUI.FormatSize(_selected.Size)).Append(" on disk");
            if (_content != null && _content.Ok && (_content.Encrypted || _content.Compressed))
                info.Append("  ·  ").Append(GameCoreEditorUI.FormatSize(_content.DecodedLength)).Append(" decoded");
            if (_selected.Modified != default) info.Append("  ·  ").Append(_selected.Modified.ToString("yyyy-MM-dd HH:mm:ss"));
            string infoText = info.ToString();

            bool offerLegacy = _raw != null && _raw.Length > 0 && !_rawHasAesHeader;
            Rect second = PaddedLine(18f);
            if (offerLegacy && width >= 470f) DrawLegacyToggle(GameCoreEditorUI.TakeRight(ref second, 178f));
            GUI.Label(second, new GUIContent(infoText, infoText), GameCoreEditorUI.RowLabelMuted);
            if (offerLegacy && width < 470f) DrawLegacyToggle(PaddedLine(18f));
        }

        private void DrawLegacyToggle(Rect rect)
        {
            bool legacy = EditorGUI.ToggleLeft(rect, new GUIContent("Treat as encrypted (legacy)",
                "Saves written before the GCA2 header existed cannot be told apart from plain binary data. Tick this to decrypt the file with the key anyway."), _legacy);
            if (legacy != _legacy)
                Defer(() =>
                {
                    if (!ConfirmLeave()) return;
                    _legacy = legacy;
                    LoadSelected();
                });
        }

        private void DrawKeyRow()
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(4f);
            GUILayout.Label("Passphrase", GameCoreEditorUI.RowLabelMuted, GUILayout.Width(70f), GUILayout.Height(18f));
            EditorGUI.BeginChangeCheck();
            string typed = _showPassphrase
                ? EditorGUILayout.TextField(_passphrase, GUILayout.MinWidth(40f))
                : EditorGUILayout.PasswordField(_passphrase, GUILayout.MinWidth(40f));
            if (EditorGUI.EndChangeCheck())
            {
                _passphrase = typed ?? "";
                SessionState.SetString(K + "Passphrase", _passphrase);
            }
            _showPassphrase = GUILayout.Toggle(_showPassphrase, "Show", EditorStyles.miniButton, GUILayout.Width(44f));
            if (GUILayout.Button(new GUIContent("From scene", "Take the passphrase typed into GameCoreRoot / StorageInstallerBehaviour in the open scene."), EditorStyles.miniButton, GUILayout.Width(78f)))
                Defer(UseScenePassphrase);
            if (GUILayout.Button(new GUIContent("Decode", "Decode the selected save again with the current key sources."), EditorStyles.miniButton, GUILayout.Width(56f)))
                Defer(() =>
                {
                    if (ConfirmLeave()) LoadSelected();
                });
            EditorGUILayout.EndHorizontal();
        }

        private void DrawViewToolbar(bool editable)
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(4f);
            if (GUILayout.Toggle(!_viewRaw, "Decoded", EditorStyles.miniButtonLeft, GUILayout.Width(64f)) && _viewRaw) SetViewRaw(false);
            if (GUILayout.Toggle(_viewRaw, new GUIContent("Raw (hex)", "Hex dump of the first 4 KB exactly as stored."), EditorStyles.miniButtonRight, GUILayout.Width(72f)) && !_viewRaw) SetViewRaw(true);
            GUILayout.Space(8f);
            using (new EditorGUI.DisabledScope(!editable))
            {
                if (GUILayout.Button(new GUIContent("Format", "Pretty-print the JSON."), EditorStyles.miniButtonLeft, GUILayout.Width(54f))) RewriteJson(true);
                if (GUILayout.Button(new GUIContent("1-Line", "Minify the JSON to a single line."), EditorStyles.miniButtonMid, GUILayout.Width(50f))) RewriteJson(false);
                if (GUILayout.Button(new GUIContent("Validate", "Check that the text is valid JSON."), EditorStyles.miniButtonRight, GUILayout.Width(60f))) ValidateText();
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            // Find: IMGUI cannot highlight inside a text area, so matches are counted and scrolled to.
            string current = _viewRaw ? _hexText : _editText;
            if (!ReferenceEquals(current, _matchText) || _find != _matchQuery)
            {
                _matchText = current;
                _matchQuery = _find;
                _matches = SaveBrowserLogic.FindMatches(current, _find);
                if (_matchIndex >= _matches.Count) _matchIndex = -1;
            }

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(4f);
            GUILayout.Label("Find", GameCoreEditorUI.RowLabelMuted, GUILayout.Width(32f), GUILayout.Height(18f));
            string find = GameCoreEditorUI.SearchField(_find, 80f);
            if (find != _find)
            {
                _find = find;
                _matchIndex = -1;
            }
            string label = string.IsNullOrEmpty(_find) ? "" : (_matchIndex >= 0 ? (_matchIndex + 1) + " / " : "") + _matches.Count + (_matches.Count == 1 ? " match" : " matches");
            GUILayout.Label(label, GameCoreEditorUI.RowLabelMuted, GUILayout.Width(96f), GUILayout.Height(18f));
            using (new EditorGUI.DisabledScope(_matches.Count == 0))
            {
                if (GUILayout.Button(new GUIContent("Prev", "Scroll to the previous match."), EditorStyles.miniButtonLeft, GUILayout.Width(42f))) GoToMatch(-1);
                if (GUILayout.Button(new GUIContent("Next", "Scroll to the next match."), EditorStyles.miniButtonRight, GUILayout.Width(42f))) GoToMatch(1);
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawActionButtons(float width, bool editable)
        {
            bool dirty = IsDirty;
            bool twoRows = width < 440f;
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(4f);
            using (new EditorGUI.DisabledScope(!dirty))
            {
                if (GUILayout.Button(new GUIContent("Save changes", dirty ? "Write the text back with the same layers the file had." : "There are no unsaved edits."), GUILayout.Width(100f)))
                    Defer(() => SaveEdits());
                if (GUILayout.Button(new GUIContent("Revert", "Throw away the edits and show what was loaded."), GUILayout.Width(58f)))
                {
                    _editText = _loadedText;
                    GUIUtility.keyboardControl = 0;
                    SetStatus("Edits reverted.", MessageType.None);
                }
            }
            if (GUILayout.Button(new GUIContent("Copy", "Copy the text shown above to the clipboard."), GUILayout.Width(48f)))
            {
                EditorGUIUtility.systemCopyBuffer = (_viewRaw ? _hexText : _editText) ?? "";
                SetStatus("Copied to the clipboard.", MessageType.None);
            }
            if (twoRows)
            {
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(4f);
            }
            using (new EditorGUI.DisabledScope(!_content.Ok || _content.IsBinary))
            {
                if (GUILayout.Button(new GUIContent("Export decoded…", "Write the decoded text to a plain file (not encrypted)."), GUILayout.Width(116f)))
                    Defer(ExportDecoded);
            }
            using (new EditorGUI.DisabledScope(!_content.Ok || _content.IsBinary))
            {
                if (GUILayout.Button(new GUIContent("Import…", "Replace the text with the content of a file. Nothing is written until you press Save changes."), GUILayout.Width(66f)))
                    Defer(ImportText);
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        // ================================================================ listing

        private void Refresh()
        {
            string keepId = _selected?.Id;
            string keepName = _selected?.Name;
            bool dirty = IsDirty;
            _entries.Clear();
            _chips.Clear();
            _folder = null;
            _folderExists = false;
            RefreshSceneConfig();

            try
            {
                if (_location == StorageLocation.PlayerPrefs) ListPlayerPrefs();
                else ListFiles();
            }
            catch (Exception ex)
            {
                SetStatus("Could not list saves: " + ex.Message, MessageType.Error);
            }

            _corruptCount = 0;
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i].Kind == SaveFileKind.Corrupt) _corruptCount++;
            RebuildVisible();

            if (keepId == null) return;
            Entry again = FindById(keepId);
            if (again != null)
            {
                again.Layers |= _selected.Layers;
                _selected = again;
                _missingOnDisk = false;
                if (!dirty) LoadSelected();
            }
            else if (dirty)
            {
                _missingOnDisk = true; // keep the edits; saving writes the file again
            }
            else
            {
                _selected = null;
                ResetDetail();
                SetStatus("'" + keepName + "' is no longer there.", MessageType.Warning);
            }
        }

        private void ListFiles()
        {
            _folder = SaveFileCodec.ResolveFolder(_location, _subFolder, _customRoot);
            if (_folder == null) return;
            _folder = Path.GetFullPath(_folder);

            string root = SaveFileCodec.ResolveRoot(_location, _customRoot);
            List<string> subFolders = SaveBrowserLogic.ListSubFoldersWithFiles(root);
            if (subFolders.Count > 0)
            {
                _chips.Add("");
                _chips.AddRange(subFolders);
            }

            _folderExists = Directory.Exists(_folder);
            if (!_folderExists) return;
            _folderWriteUtc = Directory.GetLastWriteTimeUtc(_folder);

            FileInfo[] files = new DirectoryInfo(_folder).GetFiles();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Length; i++) names.Add(files[i].Name);

            for (int i = 0; i < files.Length; i++)
            {
                FileInfo file = files[i];
                if (file.Name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                var entry = new Entry
                {
                    Name = file.Name,
                    Path = file.FullName,
                    Kind = SaveBrowserLogic.ClassifyFileName(file.Name),
                    HasBackup = names.Contains(file.Name + ".bak")
                };
                try
                {
                    entry.Size = file.Length;
                    entry.Modified = file.LastWriteTime;
                }
                catch (IOException) { } // deleted between listing and reading
                if (entry.Size > 0 && _entries.Count < MaxHeaderReads)
                    entry.Layers = SaveBrowserLogic.DetectLayers(SaveBrowserLogic.ReadHeader(file.FullName));
                _entries.Add(entry);
            }
        }

        private void ListPlayerPrefs()
        {
            var backend = new PlayerPrefsBackend();
            string sub = string.IsNullOrWhiteSpace(_subFolder) ? "" : _subFolder;
            var options = new StorageOptions { Location = StorageLocation.PlayerPrefs, SubFolder = sub };
            foreach (string key in backend.ListKeys(options))
                AddPrefsEntry(backend, key, sub, null);

            // AudioService writes its volume settings with StorageOptions.Prefs(), i.e. without a sub folder.
            bool listed = sub.Length == 0 && _entries.Exists(e => e.Name == AudioSettingsKey);
            if (!listed && PlayerPrefs.HasKey(AudioSettingsKey))
                AddPrefsEntry(backend, AudioSettingsKey, "", "PlayerPrefs key \"" + AudioSettingsKey + "\": volume settings written by AudioService.");
        }

        private void AddPrefsEntry(PlayerPrefsBackend backend, string key, string subFolder, string note)
        {
            var entry = new Entry { Name = key, PrefsSubFolder = subFolder, Note = note, Kind = SaveFileKind.Save };
            try
            {
                byte[] raw = backend.ReadBytes(key, PrefsOptions(entry));
                entry.Size = raw?.Length ?? 0;
                entry.Layers = SaveBrowserLogic.DetectLayers(raw);
            }
            catch (FormatException)
            {
                entry.Size = PlayerPrefs.GetString(PrefsKeyOf(entry), "").Length; // not Base64: not written by the backend
            }
            _entries.Add(entry);
        }

        private void RebuildVisible()
        {
            _visibleDirty = false;
            _visible.Clear();
            _visibleBytes = 0;
            bool prefs = _location == StorageLocation.PlayerPrefs;
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry entry = _entries[i];
                // PlayerPrefs keys have no extension, so only the search applies to them.
                bool match = prefs ? GameCoreEditorUI.Matches(entry.Name, _search) : SaveBrowserLogic.MatchesFilter(entry.Name, _filter, _search);
                if (!match) continue;
                _visible.Add(entry);
                _visibleBytes += entry.Size;
            }
            _visible.Sort(CompareEntries);
        }

        private int CompareEntries(Entry a, Entry b)
        {
            int result = 0;
            if (_sortColumn == SortColumn.Size) result = a.Size.CompareTo(b.Size);
            else if (_sortColumn == SortColumn.Modified) result = a.Modified.CompareTo(b.Modified);
            if (result == 0) result = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return _sortAscending ? result : -result;
        }

        private void SetSort(SortColumn column)
        {
            if (_sortColumn == column) _sortAscending = !_sortAscending;
            else
            {
                _sortColumn = column;
                _sortAscending = column == SortColumn.Name; // newest / largest first is what one wants on the first click
            }
            EditorPrefs.SetInt(K + "SortColumn", (int)_sortColumn);
            EditorPrefs.SetBool(K + "SortAscending", _sortAscending);
            MarkVisibleDirty();
        }

        private void MarkVisibleDirty()
        {
            _visibleDirty = true;
            _repaint?.Invoke();
        }

        private void RefreshSceneConfig()
        {
            try { _hasSceneConfig = SaveBrowserLogic.TryFindSceneStorageConfig(out _sceneConfig); }
            catch (Exception) { _hasSceneConfig = false; }
        }

        private void ChangeLocation(StorageLocation location, string subFolder, string customRoot)
        {
            if (!ConfirmLeave()) return;
            _location = location;
            _subFolder = (subFolder ?? "").Trim();
            _customRoot = (customRoot ?? "").Trim();
            SaveLocationPrefs();
            _selected = null;
            ResetDetail();
            SessionState.EraseString(K + "Selected");
            _listScroll = Vector2.zero;
            GUIUtility.keyboardControl = 0;
            _status = "";
            _statusType = MessageType.None;
            Refresh();
        }

        private void SaveLocationPrefs()
        {
            EditorPrefs.SetInt(K + "Location", (int)_location);
            EditorPrefs.SetString(K + "SubFolder", _subFolder ?? "");
            EditorPrefs.SetString(K + "CustomRoot", _customRoot ?? "");
        }

        private Entry FindById(string id)
        {
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i].Id == id) return _entries[i];
            return null;
        }

        // ================================================================ loading and keys

        private void TrySelect(Entry entry, bool keepVisible)
        {
            if (entry == null || (_selected != null && _selected.Id == entry.Id)) return;
            if (!ConfirmLeave()) return;
            entry = FindById(entry.Id) ?? entry; // saving inside ConfirmLeave rebuilds the list

            _selected = entry;
            SessionState.SetString(K + "Selected", entry.Id);
            _legacy = false;
            _forceLarge = false;
            _textScroll = Vector2.zero;
            _matchIndex = -1;
            GUIUtility.keyboardControl = 0;
            LoadSelected();

            if (!keepVisible) return;
            int index = _visible.FindIndex(v => v.Id == entry.Id);
            if (index < 0) return;
            float y = index * GameCoreEditorUI.RowHeight;
            if (y < _listScroll.y) _listScroll.y = y;
            else if (y + GameCoreEditorUI.RowHeight > _listScroll.y + _listViewHeight) _listScroll.y = y + GameCoreEditorUI.RowHeight - _listViewHeight;
        }

        private void ResetDetail()
        {
            _raw = null;
            _rawHasAesHeader = false;
            _content = null;
            _loadedText = _editText = _hexText = null;
            _loadError = null;
            _tooLarge = false;
            _keySource = KeySource.None;
            _activeKey = null;
            _changedOnDisk = false;
            _missingOnDisk = false;
            _loadedWriteUtc = default;
        }

        /// <summary>Reads and decodes the selected entry. Never throws; problems end up in the detail pane and the status bar.</summary>
        private void LoadSelected()
        {
            ResetDetail();
            Entry entry = _selected;
            if (entry == null) return;

            try
            {
                if (entry.IsPrefs)
                {
                    _raw = new PlayerPrefsBackend().ReadBytes(entry.Name, PrefsOptions(entry)) ?? Array.Empty<byte>();
                    entry.Size = _raw.Length;
                }
                else
                {
                    var info = new FileInfo(entry.Path);
                    if (!info.Exists)
                    {
                        _loadError = "'" + entry.Name + "' no longer exists on disk.";
                        SetStatus(_loadError, MessageType.Warning);
                        return;
                    }
                    entry.Size = info.Length;
                    entry.Modified = info.LastWriteTime;
                    _loadedWriteUtc = info.LastWriteTimeUtc;
                    if (info.Length > SaveBrowserLogic.LargeFileBytes && !_forceLarge)
                    {
                        _tooLarge = true;
                        SetStatus("'" + entry.Name + "' is large (" + GameCoreEditorUI.FormatSize(info.Length) + "); not loaded.", MessageType.None);
                        return;
                    }
                    _raw = ReadAllBytesShared(entry.Path);
                }
            }
            catch (FormatException)
            {
                _loadError = "The PlayerPrefs value \"" + PrefsKeyOf(entry) + "\" is not Base64 data, so it was not written by the GameCore Storage module.";
                SetStatus(_loadError, MessageType.Warning);
                return;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _loadError = "Could not read '" + entry.Name + "': " + ex.Message + "\nThe file may be locked by the running game or another program.";
                SetStatus("Could not read '" + entry.Name + "': " + ex.Message, MessageType.Error);
                return;
            }

            _hexText = SaveBrowserLogic.HexDump(_raw);
            _rawHasAesHeader = SaveFileCodec.HasAesHeader(_raw, out string header);
            if (_raw.Length == 0)
                _content = new SaveFileContent { Text = "" }; // zero-byte file: nothing to decode, but it can be given content
            else if (_rawHasAesHeader || _legacy)
                _content = DecodeEncrypted(_raw, header);
            else
                _content = SaveFileCodec.Decode(_raw, null, false);

            _loadedText = _editText = _content.Ok ? (_content.Text ?? "") : "";
            if (_content.Encrypted) entry.Layers |= SaveFileLayers.Aes;
            if (_content.Ok && _content.Compressed) entry.Layers |= SaveFileLayers.GZip;

            if (!_content.Ok) SetStatus(_content.Error, MessageType.Warning);
            else if (_raw.Length == 0) SetStatus("'" + entry.Name + "' is empty (0 bytes).", MessageType.None);
            else SetStatus("Loaded '" + entry.Name + "' (" + _content.DescribeLayers() + ").", MessageType.None);
        }

        /// <summary>Tries every key source in order: running game, typed passphrase, scene passphrase, GameCoreRoot.RuntimeSaveKeyProvider.</summary>
        private SaveFileContent DecodeEncrypted(byte[] raw, string header)
        {
            SaveFileContent failed = null;

            if (TryGetRunningService(out StorageService service))
            {
                try
                {
                    byte[] decrypted = service.DecodePayload(raw, true, false);
                    // The codec peels GZip (detected from the decrypted bytes) and classifies the text.
                    SaveFileContent content = decrypted.Length == 0 ? new SaveFileContent { Text = "" } : SaveFileCodec.Decode(decrypted, null, false);
                    content.Encrypted = true;
                    content.EncryptionHeader = header;
                    content.RawLength = raw.Length;
                    if (content.Ok)
                    {
                        _keySource = KeySource.RunningGame;
                        return content;
                    }
                    failed = content;
                }
                catch (Exception)
                {
                    // The running game uses another key for this file; try the other sources.
                }
            }

            if (TryPassphrase(raw, _passphrase, KeySource.Typed, ref failed, out SaveFileContent typed)) return typed;
            string scene = null;
            try { scene = SaveFileCodec.FindScenePassphrase(out _); }
            catch (Exception) { }
            if (TryPassphrase(raw, scene, KeySource.Scene, ref failed, out SaveFileContent fromScene)) return fromScene;
            if (TryPassphrase(raw, RuntimeProviderKey(), KeySource.RuntimeProvider, ref failed, out SaveFileContent provided)) return provided;

            return failed ?? SaveFileCodec.Decode(raw, null, _legacy);
        }

        private bool TryPassphrase(byte[] raw, string passphrase, KeySource source, ref SaveFileContent failed, out SaveFileContent content)
        {
            content = null;
            if (string.IsNullOrEmpty(passphrase)) return false;
            content = SaveFileCodec.Decode(raw, passphrase, _legacy);
            if (content.Ok)
            {
                _keySource = source;
                _activeKey = passphrase;
                return true;
            }
            if (failed == null) failed = content;
            return false;
        }

        private static string RuntimeProviderKey()
        {
            try
            {
                Func<string> provider = GameCoreRoot.RuntimeSaveKeyProvider;
                return provider != null ? provider() : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool TryGetRunningService(out StorageService service)
        {
            service = null;
            if (!Application.isPlaying) return false;
            try
            {
                ServiceContainer root = GameCoreContext.RootContainer;
                if (root == null || !root.TryResolve<IStorageService>(out IStorageService resolved)) return false;
                service = resolved as StorageService;
                return service != null && service.HasEncryptionKey;
            }
            catch (Exception)
            {
                service = null;
                return false;
            }
        }

        private static string KeySourceLabel(KeySource source)
        {
            switch (source)
            {
                case KeySource.RunningGame: return "key: running game";
                case KeySource.Typed: return "key: typed";
                case KeySource.Scene: return "key: scene";
                case KeySource.RuntimeProvider: return "key: runtime provider";
                default: return "";
            }
        }

        private void UseScenePassphrase()
        {
            string found = SaveFileCodec.FindScenePassphrase(out string source);
            if (found == null)
            {
                SetStatus("No passphrase is typed into GameCoreRoot / StorageInstallerBehaviour in the open scene. If the game builds its key in code, enter Play Mode once and select the file again.", MessageType.Warning);
                return;
            }
            _passphrase = found;
            SessionState.SetString(K + "Passphrase", found);
            GUIUtility.keyboardControl = 0;
            if (_selected != null && !IsDirty) LoadSelected();
            if (_content == null || _content.Ok) SetStatus("Passphrase taken from " + source + ".", MessageType.None);
        }

        private void ReloadFromDisk()
        {
            if (_selected == null) return;
            if (IsDirty && !EditorUtility.DisplayDialog("Reload from disk",
                    "Discard your unsaved edits to '" + _selected.Name + "' and load the version that is on disk now?", "Reload", "Cancel"))
                return;
            GUIUtility.keyboardControl = 0;
            LoadSelected();
        }

        /// <summary>Asks Save / Discard / Cancel when there are unsaved edits. True when the caller may go on.</summary>
        private bool ConfirmLeave()
        {
            if (!IsDirty) return true;
            int choice = EditorUtility.DisplayDialogComplex("Unsaved edits",
                "'" + _selected.Name + "' has edits that were not saved.\n\nSave writes them to the file; Discard loses them.", "Save", "Cancel", "Discard");
            if (choice == 0) return SaveEdits();
            if (choice == 1) return false;
            _editText = _loadedText;
            GUIUtility.keyboardControl = 0;
            return true;
        }

        // ================================================================ text operations

        private void SetViewRaw(bool raw)
        {
            _viewRaw = raw;
            _textScroll = Vector2.zero;
            _matchIndex = -1;
            GUIUtility.keyboardControl = 0;
        }

        private void RewriteJson(bool indented)
        {
            try
            {
                _editText = indented ? SaveBrowserLogic.FormatJson(_editText) : SaveBrowserLogic.MinifyJson(_editText);
                GUIUtility.keyboardControl = 0; // a focused text area keeps showing its own buffer
                SetStatus(indented ? "Formatted." : "Minified to one line.", MessageType.None);
            }
            catch (Exception ex)
            {
                SetStatus("Not valid JSON: " + ex.Message, MessageType.Error);
            }
        }

        private void ValidateText()
        {
            string error = SaveBrowserLogic.ValidateJson(_editText, out int line, out _);
            if (error == null)
            {
                SetStatus("Valid JSON.", MessageType.None);
                return;
            }
            SetStatus("Invalid JSON: " + error, MessageType.Error);
            if (line > 0) ScrollToLine(line - 1);
        }

        private void GoToMatch(int step)
        {
            if (_matches.Count == 0) return;
            _matchIndex = _matchIndex < 0 ? (step > 0 ? 0 : _matches.Count - 1) : (_matchIndex + step + _matches.Count) % _matches.Count;
            ScrollToLine(_matches[_matchIndex]);
        }

        private void ScrollToLine(int line)
        {
            float lineHeight = Mathf.Max(1f, GameCoreEditorUI.CodeArea.lineHeight);
            _textScroll.y = Mathf.Max(0f, line * lineHeight - lineHeight * 2f);
        }

        private void ExportDecoded()
        {
            if (_selected == null || _content == null) return;
            string extension = _content.IsJson ? "json" : "txt";
            string path = EditorUtility.SaveFilePanel("Export decoded save", "", Path.GetFileNameWithoutExtension(SaveBrowserLogic.GetPrimaryFileName(_selected.Name)) + "." + extension, extension);
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                File.WriteAllText(path, _editText ?? "", new UTF8Encoding(false));
                SetStatus("Exported (not encrypted) to " + path, MessageType.None);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                SetStatus("Export failed: " + ex.Message, MessageType.Error);
            }
        }

        private void ImportText()
        {
            if (_selected == null || _content == null) return;
            string path = EditorUtility.OpenFilePanel("Import text into '" + _selected.Name + "'", "", "");
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                byte[] bytes = ReadAllBytesShared(path);
                // Accept an exported plain file as well as another GameCore save (decoded with the current key sources).
                SaveFileContent imported = SaveFileCodec.HasAesHeader(bytes, out string header) ? DecodeForImport(bytes, header) : SaveFileCodec.Decode(bytes, null, false);
                if (bytes.Length > 0 && (!imported.Ok || imported.IsBinary))
                {
                    SetStatus("Import failed: " + (imported.Ok ? "the file is binary, not text." : imported.Error), MessageType.Error);
                    return;
                }
                _editText = imported.Text ?? "";
                _viewRaw = false;
                _textScroll = Vector2.zero;
                GUIUtility.keyboardControl = 0;
                SetStatus("Imported " + Path.GetFileName(path) + ". Not saved yet: press Save changes to write it.", MessageType.Warning);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                SetStatus("Import failed: " + ex.Message, MessageType.Error);
            }
        }

        // Decoding an imported file must not change the key source of the save being edited.
        private SaveFileContent DecodeForImport(byte[] bytes, string header)
        {
            KeySource source = _keySource;
            string key = _activeKey;
            bool legacy = _legacy;
            _legacy = false;
            try { return DecodeEncrypted(bytes, header); }
            finally
            {
                _keySource = source;
                _activeKey = key;
                _legacy = legacy;
            }
        }

        // ================================================================ writing

        /// <summary>Writes the edited text back with the layers the save had. Returns false when nothing was written.</summary>
        private bool SaveEdits()
        {
            Entry entry = _selected;
            if (entry == null || _content == null || !_content.Ok || _content.IsBinary) return false;
            string text = _editText ?? "";

            if (_content.IsJson)
            {
                string error = SaveBrowserLogic.ValidateJson(text, out _, out _);
                if (error != null && !EditorUtility.DisplayDialog("Invalid JSON",
                        "The text is no longer valid JSON, so the game will fail to load this save:\n\n" + error, "Save anyway", "Cancel"))
                    return false;
            }

            bool keepsBackup = !entry.IsPrefs && entry.Kind == SaveFileKind.Save && !_missingOnDisk;
            if (_changedOnDisk && !EditorUtility.DisplayDialog("File changed on disk",
                    "'" + entry.Name + "' was changed on disk after it was loaded (the game probably saved).\n\nOverwrite it with your edits?" +
                    (keepsBackup ? " The version on disk is kept as " + entry.Name + ".bak." : " The version on disk is lost."), "Overwrite", "Cancel"))
                return false;
            if (!keepsBackup && !_missingOnDisk && !_changedOnDisk && !EditorUtility.DisplayDialog("Overwrite without backup",
                    "Overwrite " + (entry.IsPrefs ? "the PlayerPrefs value \"" + PrefsKeyOf(entry) + "\"" : "'" + entry.Name + "'") +
                    "?\n\nNo backup copy is made for " + (entry.IsPrefs ? "PlayerPrefs values" : "backup, corrupt and temp files") + ", so the current content is lost.", "Overwrite", "Cancel"))
                return false;

            try
            {
                byte[] bytes = EncodeForSave(text);
                if (entry.IsPrefs)
                {
                    new PlayerPrefsBackend().WriteBytes(entry.Name, bytes, PrefsOptions(entry));
                }
                else
                {
                    if (keepsBackup && File.Exists(entry.Path)) File.Copy(entry.Path, entry.Path + ".bak", true);
                    File.WriteAllBytes(entry.Path, bytes);
                }
            }
            catch (Exception ex)
            {
                SetStatus("Save failed: " + ex.Message, MessageType.Error);
                return false;
            }

            string layers = _content.DescribeLayers();
            _loadedText = _editText; // clean, so Refresh reloads the file from disk
            _missingOnDisk = false;
            GUIUtility.keyboardControl = 0;
            Refresh();
            SetStatus("Saved '" + entry.Name + "' (" + layers + ")." + (keepsBackup ? " Previous version kept as " + entry.Name + ".bak." : ""), MessageType.None);
            return true;
        }

        private byte[] EncodeForSave(string text)
        {
            if (!_content.Encrypted) return SaveFileCodec.Encode(text, false, _content.Compressed, null);

            if (_keySource == KeySource.RunningGame)
            {
                if (TryGetRunningService(out StorageService service))
                    return service.EncodePayload(new UTF8Encoding(false).GetBytes(text), true, _content.Compressed);

                // The game stopped: look for a passphrase that can read the original bytes.
                SaveFileContent ignored = null;
                KeySource source = _keySource;
                bool found = _raw != null && (TryPassphrase(_raw, _passphrase, KeySource.Typed, ref ignored, out _) ||
                                              TryPassphrase(_raw, SaveFileCodec.FindScenePassphrase(out _), KeySource.Scene, ref ignored, out _) ||
                                              TryPassphrase(_raw, RuntimeProviderKey(), KeySource.RuntimeProvider, ref ignored, out _));
                if (!found)
                {
                    _keySource = source;
                    throw new InvalidOperationException("this save was decoded with the running game's key and the game is no longer running. Enter Play Mode again, or type the passphrase, then save.");
                }
            }

            if (string.IsNullOrEmpty(_activeKey))
                throw new InvalidOperationException("no key is available to encrypt the save. Type the passphrase and press Decode first.");
            return SaveFileCodec.Encode(text, true, _content.Compressed, _activeKey);
        }

        private void DeleteEntry(Entry entry)
        {
            if (entry == null) return;
            bool isSelected = _selected != null && _selected.Id == entry.Id;
            string what = entry.IsPrefs ? "the PlayerPrefs value \"" + PrefsKeyOf(entry) + "\"" : "'" + entry.Name + "'\nin " + _folder;
            if (!EditorUtility.DisplayDialog("Delete save",
                    "Delete " + what + "?\n\n" + (isSelected && IsDirty ? "Your unsaved edits are lost too. " : "") +
                    (entry.HasBackup ? "Its backup (" + entry.Name + ".bak) is kept. " : "") + "This cannot be undone.", "Delete", "Cancel"))
                return;

            int index = _visible.FindIndex(v => v.Id == entry.Id);
            try
            {
                if (entry.IsPrefs) new PlayerPrefsBackend().Delete(entry.Name, PrefsOptions(entry));
                else File.Delete(entry.Path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                SetStatus("Could not delete '" + entry.Name + "': " + ex.Message, MessageType.Error);
                return;
            }

            if (isSelected)
            {
                _selected = null;
                ResetDetail();
                SessionState.EraseString(K + "Selected");
            }
            Refresh();
            if (isSelected && _visible.Count > 0 && index >= 0)
            {
                // Keep the keyboard flow going: select the row that took the deleted one's place.
                _selected = _visible[Mathf.Min(index, _visible.Count - 1)];
                SessionState.SetString(K + "Selected", _selected.Id);
                LoadSelected();
            }
            SetStatus("Deleted '" + entry.Name + "'.", MessageType.None);
        }

        private void DeleteAllListed()
        {
            if (_visible.Count == 0) return;
            bool prefs = _location == StorageLocation.PlayerPrefs;
            string where = prefs ? "PlayerPrefs" + (string.IsNullOrWhiteSpace(_subFolder) ? "" : " / \"" + _subFolder + "\"") : _folder;
            if (!EditorUtility.DisplayDialog("Delete all listed",
                    "Delete the " + _visible.Count + " listed item(s) in:\n" + where + "\n\n" +
                    "Backups (.bak) in the list are deleted too" + (IsDirty ? ", and your unsaved edits are lost" : "") + ". This cannot be undone.",
                    "Delete " + _visible.Count + " item(s)", "Cancel"))
                return;

            var backend = new PlayerPrefsBackend();
            int deleted = 0;
            string firstError = null;
            foreach (Entry entry in _visible.ToArray())
            {
                try
                {
                    if (entry.IsPrefs) backend.Delete(entry.Name, PrefsOptions(entry));
                    else File.Delete(entry.Path);
                    deleted++;
                    if (_selected != null && _selected.Id == entry.Id)
                    {
                        _selected = null;
                        ResetDetail();
                        SessionState.EraseString(K + "Selected");
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (firstError == null) firstError = entry.Name + ": " + ex.Message;
                }
            }

            Refresh();
            if (firstError != null) SetStatus("Deleted " + deleted + " item(s); some could not be deleted (" + firstError + ")", MessageType.Error);
            else SetStatus("Deleted " + deleted + " item(s).", MessageType.None);
        }

        private void DeleteAllPlayerPrefs()
        {
            if (!StorageEditorMenu.ConfirmClearPlayerPrefs()) return;
            PlayerPrefs.DeleteAll();
            PlayerPrefs.Save();
            if (_selected != null && _selected.IsPrefs)
            {
                _selected = null;
                ResetDetail();
            }
            Refresh();
            SetStatus("All PlayerPrefs of this project were deleted.", MessageType.None);
        }

        private void DuplicateAsBackup(Entry entry)
        {
            string target = entry.Path + ".bak";
            try
            {
                if (File.Exists(target) && !EditorUtility.DisplayDialog("Replace backup",
                        "'" + entry.Name + ".bak' already exists. Replace it with a copy of '" + entry.Name + "'? The existing backup is lost.", "Replace", "Cancel"))
                    return;
                File.Copy(entry.Path, target, true);
                Refresh();
                SetStatus("Copied '" + entry.Name + "' to '" + entry.Name + ".bak'.", MessageType.None);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                SetStatus("Could not create the backup: " + ex.Message, MessageType.Error);
            }
        }

        private void RestoreBackup(string backupPath, string targetPath)
        {
            string targetName = Path.GetFileName(targetPath);
            bool targetSelected = _selected != null && _selected.Id == targetPath;
            try
            {
                if (!File.Exists(backupPath))
                {
                    SetStatus("'" + Path.GetFileName(backupPath) + "' no longer exists.", MessageType.Warning);
                    Refresh();
                    return;
                }
                if (!EditorUtility.DisplayDialog("Restore from backup",
                        "Replace '" + targetName + "' with '" + Path.GetFileName(backupPath) + "'?\n\n" +
                        (File.Exists(targetPath) ? "The current content of '" + targetName + "' is lost" : "'" + targetName + "' is created") +
                        (targetSelected && IsDirty ? ", together with your unsaved edits" : "") + ". The backup file itself is kept.", "Restore", "Cancel"))
                    return;

                File.Copy(backupPath, targetPath, true);
                if (targetSelected) _editText = _loadedText; // edits were declared lost above
                Refresh();
                SetStatus("Restored '" + targetName + "' from its backup.", MessageType.None);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                SetStatus("Could not restore the backup: " + ex.Message, MessageType.Error);
            }
        }

        // ================================================================ helpers

        private static StorageOptions PrefsOptions(Entry entry) =>
            new StorageOptions { Location = StorageLocation.PlayerPrefs, SubFolder = entry.PrefsSubFolder };

        private static string PrefsKeyOf(Entry entry) =>
            string.IsNullOrWhiteSpace(entry.PrefsSubFolder) ? entry.Name : entry.PrefsSubFolder + "/" + entry.Name;

        // Shared read, so a save the running game has open for writing can still be read.
        private static byte[] ReadAllBytesShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var memory = new MemoryStream((int)Math.Min(stream.Length, int.MaxValue)))
            {
                stream.CopyTo(memory);
                return memory.ToArray();
            }
        }

        private static Rect PaddedLine(float height)
        {
            Rect rect = GUILayoutUtility.GetRect(10f, height, GUILayout.ExpandWidth(true));
            return new Rect(rect.x + 4f, rect.y, Mathf.Max(0f, rect.width - 8f), rect.height);
        }

        private static Rect LabeledLine(string label)
        {
            Rect rect = PaddedLine(21f);
            rect.y += 1f;
            rect.height = 18f;
            GUI.Label(GameCoreEditorUI.TakeLeft(ref rect, 68f), label, GameCoreEditorUI.RowLabelMuted);
            return rect;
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

        private void SetStatus(string message, MessageType type)
        {
            _status = message ?? "";
            _statusType = type;
        }

        /// <summary>
        /// Runs an action after the current GUI pass. Dialogs, file panels and list rebuilds must not run in the middle
        /// of an IMGUI layout, so every button that leads to one goes through here.
        /// </summary>
        private void Defer(Action action)
        {
            Action repaint = GameCoreEditorUI.RepaintHost ?? _repaint;
            EditorApplication.delayCall += () =>
            {
                if (_disposed) return;
                try
                {
                    action();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    SetStatus(ex.Message, MessageType.Error);
                }
                catch (Exception ex)
                {
                    SetStatus("Unexpected error: " + ex.Message, MessageType.Error);
                    Debug.LogException(ex);
                }
                repaint?.Invoke();
            };
        }
    }
}
#endif
