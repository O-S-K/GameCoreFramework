#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using GameCore.Abstractions;
using GameCore.Audio;
using GameCore.Editor.AudioTools;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// Audio editor for one sound at a time: the clips of an entry and how they are picked, and a waveform editor with
    /// draggable trims and fades, pan, pitch, delay, effects, automation, a level meter and "Save as new clip".
    /// Everything is stored as <see cref="AudioClipEdit"/> in the library; the audio files are not touched.
    /// </summary>
    public sealed partial class AudioEditorTab : IGameCoreDashboardTab, IGameCoreFillTab
    {
        private const string Prefs = "GameCore.AudioEditor.";
        private const float ClipRowHeight = 34f;
        private const float MinTopHeight = 150f;

        private static readonly AudioChannel[] Channels = (AudioChannel[])Enum.GetValues(typeof(AudioChannel));
        private static readonly string[] PlayModeNames = { "Random, no repeat", "Random by weight", "Shuffle", "Sequence", "First only" };
        private static readonly Color WaveColor = new Color(1f, 0.60f, 0.13f);

        // ---- what is being edited
        private readonly List<AudioLibrarySO> _libraries = new List<AudioLibrarySO>();
        private string[] _libraryNames = Array.Empty<string>();
        private AudioLibrarySO _library;
        private SerializedObject _serialized;
        private AudioClipEntry _entry;
        private int _entryIndex = -1;
        private int _slot;
        private readonly List<AudioClip> _clips = new List<AudioClip>();
        private AudioClip _clip;
        private AudioClipEdit _edit; // the stored settings of _clip, or a default draft until the first change
        private bool _editStored;
        private bool _keyMode; // the sound has no clip, only an Addressables key: edit the clip loaded under that key

        // ---- ui state
        private readonly SplitState _split = new SplitState(210f) { MinLeft = 150f, MinRight = 360f };
        private float _topHeight = 250f;
        private bool _draggingTop;
        private string _search = "";
        private bool _overallPage;
        private bool _loopPreview;
        private bool _showAutomation = true;
        private readonly HashSet<string> _collapsed = new HashSet<string>();
        private Vector2 _treeScroll, _clipScroll, _bottomScroll;
        private AudioBakeOptions _bake;
        private string _status = "";
        private MessageType _statusType;
        private double _statusTime;
        private readonly List<Action> _deferred = new List<Action>();

        private static AudioClipEdit _clipboard;

        public string Id => "core.audio.editor";
        public string Title => "Audio Editor";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 31;
        public string BadgeText => "";

        // ================================================================ lifecycle

        public void OnEnable()
        {
            _split.LeftWidth = EditorPrefs.GetFloat(Prefs + "TreeWidth", 210f);
            _topHeight = EditorPrefs.GetFloat(Prefs + "TopHeight", 250f);
            _loopPreview = EditorPrefs.GetBool(Prefs + "Loop", false);
            _showAutomation = EditorPrefs.GetBool(Prefs + "Automation", true);
            _search = SessionState.GetString(Prefs + "Search", "");

            RefreshLibraries();
            AudioLibrarySO remembered = AudioDashboardTab.LoadLastEditedLibrary();
            SetLibrary(remembered != null ? remembered : (_libraries.Count > 0 ? _libraries[0] : null));
            SelectEntry(SessionState.GetInt(Prefs + "Entry", 0), SessionState.GetInt(Prefs + "Slot", 0));

            EditorApplication.projectChanged += OnProjectChanged;
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        public void OnDisable()
        {
            EditorApplication.projectChanged -= OnProjectChanged;
            Undo.undoRedoPerformed -= OnUndoRedo;
            EditorPrefs.SetFloat(Prefs + "TreeWidth", _split.LeftWidth);
            EditorPrefs.SetFloat(Prefs + "TopHeight", _topHeight);
            EditorPrefs.SetBool(Prefs + "Loop", _loopPreview);
            EditorPrefs.SetBool(Prefs + "Automation", _showAutomation);
            _deferred.Clear();
            AudioPreviewPlayer.Dispose();
            AudioWaveform.ClearCache();
            ReleaseWaveformTexture();
            _serialized?.Dispose();
            _serialized = null;
        }

        public void OnInspectorUpdate() { }

        private void OnProjectChanged()
        {
            AudioWaveform.ClearCache();
            ReleaseWaveformTexture();
            RefreshLibraries();
            GameCoreEditorUI.Repaint();
        }

        private void OnUndoRedo()
        {
            AudioPreviewPlayer.Stop(); // the running preview may hold settings Undo has replaced
            GameCoreEditorUI.Repaint();
        }

        /// <summary>Opens the editor window on one sound.</summary>
        public static void Open(AudioLibrarySO library, int entryIndex)
        {
            GameCoreToolWindow window = GameCoreToolWindow.Open<AudioEditorTab>("GameCore Audio Editor", new Vector2(760f, 560f));
            if (!(window.Tab is AudioEditorTab tab) || library == null) return;
            tab.SetLibrary(library);
            tab.SelectEntry(entryIndex, 0);
            window.Repaint();
        }

        // ================================================================ public logic (unit-testable)

        /// <summary>The clips an entry can play, in slot order: its variations, or else its single clip. May contain nulls.</summary>
        public static void GetClips(AudioClipEntry entry, List<AudioClip> results)
        {
            results.Clear();
            if (entry == null) return;
            if (entry.Variations != null && entry.Variations.Length > 0) results.AddRange(entry.Variations);
            else if (entry.DirectClip != null) results.Add(entry.DirectClip);
        }

        /// <summary>Stores the clips of an entry: one goes to DirectClip, several to Variations with the first as DirectClip.</summary>
        public static void SetClips(AudioClipEntry entry, List<AudioClip> clips)
        {
            entry.DirectClip = clips.Count > 0 ? clips[0] : null;
            entry.Variations = clips.Count > 1 ? clips.ToArray() : Array.Empty<AudioClip>();
            entry.PruneClipEdits();
        }

        /// <summary>
        /// Puts a baked clip in the place of the original. Only what is not part of the new file is carried over: effects and
        /// the random weight.
        /// </summary>
        public static void ReplaceWithBaked(AudioClipEntry entry, int slot, AudioClip baked)
        {
            var clips = new List<AudioClip>();
            GetClips(entry, clips);
            if (slot < 0 || slot >= clips.Count) return;
            AudioClipEdit old = entry.GetClipEdit(clips[slot]);
            AudioClipEdit kept = null;
            if (old != null)
            {
                AudioClipEdit copy = old.Clone();
                kept = new AudioClipEdit { Clip = baked, Weight = copy.Weight, Effects = copy.Effects };
            }
            clips[slot] = baked;
            SetClips(entry, clips);
            if (kept == null || kept.IsDefault) return;
            if (entry.ClipEdits == null) entry.ClipEdits = new List<AudioClipEdit>();
            entry.ClipEdits.RemoveAll(e => e != null && e.Clip == baked);
            entry.ClipEdits.Add(kept);
        }

        // ================================================================ data

        private void RefreshLibraries()
        {
            _libraries.Clear();
            foreach (string guid in AssetDatabase.FindAssets("t:AudioLibrarySO"))
            {
                var library = AssetDatabase.LoadAssetAtPath<AudioLibrarySO>(AssetDatabase.GUIDToAssetPath(guid));
                if (library != null && !_libraries.Contains(library)) _libraries.Add(library);
            }
            _libraries.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            _libraryNames = new string[_libraries.Count];
            for (int i = 0; i < _libraries.Count; i++) _libraryNames[i] = _libraries[i].name.Replace('/', '-');
        }

        private void SetLibrary(AudioLibrarySO library)
        {
            if (library == _library) return;
            AudioPreviewPlayer.Stop();
            _library = library;
            _serialized?.Dispose();
            _serialized = library != null ? new SerializedObject(library) : null;
            SelectEntry(0, 0);
        }

        private void SelectEntry(int index, int slot)
        {
            if (index != _entryIndex) AudioPreviewPlayer.Stop();
            _entryIndex = index;
            _slot = slot;
            SessionState.SetInt(Prefs + "Entry", index);
            SessionState.SetInt(Prefs + "Slot", slot);
            RefreshSelection();
            GameCoreEditorUI.Repaint();
        }

        private void SelectSlot(int slot)
        {
            if (slot == _slot) return;
            SelectEntry(_entryIndex, slot);
        }

        /// <summary>Re-reads the selected entry and clip; runs on every Layout so Undo and outside edits are picked up.</summary>
        private void RefreshSelection()
        {
            int count = _library != null && _library.Entries != null ? _library.Entries.Count : 0;
            _entryIndex = count == 0 ? -1 : Mathf.Clamp(_entryIndex, 0, count - 1);
            _entry = _entryIndex >= 0 ? _library.Entries[_entryIndex] : null;
            GetClips(_entry, _clips);
            _keyMode = _entry != null && _clips.Count == 0 && !string.IsNullOrEmpty(_entry.AddressablesKey);
            _slot = Mathf.Clamp(_slot, 0, Mathf.Max(0, _clips.Count - 1));
            AudioClip clip = _keyMode ? KeyPreviewClip(_entry.AddressablesKey) : _slot < _clips.Count ? _clips[_slot] : null;
            if (clip != _clip)
            {
                _clip = clip;
                ResetView();
                MeasureClip();
            }

            if (_keyMode)
            {
                AudioClipEdit keyEdit = _entry.GetKeyEdit();
                if (keyEdit != null) _edit = keyEdit;
                else if (_editStored || _edit == null || _edit.Clip != null || _edit.AddressablesKey != _entry.AddressablesKey)
                    _edit = new AudioClipEdit { AddressablesKey = _entry.AddressablesKey };
                _editStored = keyEdit != null;
                return;
            }

            AudioClipEdit stored = _entry != null ? _entry.GetClipEdit(clip) : null;
            if (stored != null) _edit = stored;
            else if (_editStored || _edit == null || _edit.Clip != clip) _edit = new AudioClipEdit { Clip = clip };
            _editStored = stored != null;
        }

        /// <summary>
        /// Clip to show and preview for a sound loaded by key. Addressables' default address is the asset path, which is
        /// tried first; otherwise the clip picked by hand in this editor session.
        /// </summary>
        private static AudioClip KeyPreviewClip(string key)
        {
            var clip = key.StartsWith("Assets/", StringComparison.Ordinal) ? AssetDatabase.LoadAssetAtPath<AudioClip>(key) : null;
            if (clip != null) return clip;
            string path = AssetDatabase.GUIDToAssetPath(SessionState.GetString(Prefs + "KeyPreview." + key, ""));
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<AudioClip>(path);
        }

        private void DrawKeyRow()
        {
            string key = _entry.AddressablesKey;
            Rect rect = GUILayoutUtility.GetRect(10f, ClipRowHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowSelected);
            Rect label = GameCoreEditorUI.TakeLeft(ref rect, Mathf.Min(260f, rect.width * 0.5f));
            GUI.Label(label, new GUIContent("Addressables: " + key, "The settings below apply to the clip loaded under this key."), GameCoreEditorUI.RowLabel);
            bool fromPath = key.StartsWith("Assets/", StringComparison.Ordinal) && AssetDatabase.LoadAssetAtPath<AudioClip>(key) != null;
            using (new EditorGUI.DisabledScope(fromPath))
            {
                EditorGUI.BeginChangeCheck();
                var picked = (AudioClip)EditorGUI.ObjectField(new Rect(rect.x + 4f, rect.y + 8f, rect.width - 8f, 18f),
                    new GUIContent("", fromPath ? "Found by its address." : "Pick the clip this key loads, to see and hear it here. Not stored in the library."),
                    _clip, typeof(AudioClip), false);
                if (EditorGUI.EndChangeCheck())
                    SessionState.SetString(Prefs + "KeyPreview." + key, picked != null ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(picked)) : "");
            }
        }

        /// <summary>Call before changing <c>_edit</c>: registers Undo and puts the draft into the library on the first change.</summary>
        private void BeginEdit(string undoName)
        {
            Undo.RecordObject(_library, undoName);
            if (!_editStored)
            {
                if (_entry.ClipEdits == null) _entry.ClipEdits = new List<AudioClipEdit>();
                _entry.ClipEdits.Add(_edit);
                _editStored = true;
            }
            AudioDashboardTab.MarkDirty(_library);
        }

        private void ChangeClips(string undoName, Action<List<AudioClip>> change)
        {
            var clips = new List<AudioClip>(_clips);
            Undo.RecordObject(_library, undoName);
            change(clips);
            SetClips(_entry, clips);
            AudioDashboardTab.MarkDirty(_library);
            RefreshSelection();
        }

        private void Defer(Action action) => _deferred.Add(action);

        private void SetStatus(string message, MessageType type = MessageType.None)
        {
            _status = message ?? "";
            _statusType = type;
            _statusTime = EditorApplication.timeSinceStartup;
            GameCoreEditorUI.Repaint();
        }

        // ================================================================ preview

        private bool IsPlaying(AudioClip clip) => AudioPreviewPlayer.IsPlaying(clip);

        private void Play(AudioClip clip, float from = -1f)
        {
            if (clip == null || _entry == null) return;
            AudioPreviewPlayer.RepaintCallback = GameCoreEditorUI.RepaintHost;
            AudioPreviewPlayer.PlayEdited(clip, EditOf(clip), _entry.DefaultVolume, _entry.Pitch, _loopPreview, from);
        }

        private AudioClipEdit EditOf(AudioClip clip)
        {
            if (clip == _clip) return _edit;
            return _entry.GetClipEdit(clip) ?? new AudioClipEdit { Clip = clip };
        }

        private void TogglePlay()
        {
            if (AudioPreviewPlayer.IsPlayingAny) AudioPreviewPlayer.Stop();
            else Play(_clip);
        }

        // ================================================================ gui

        public void OnGUI()
        {
            if (Event.current.type == EventType.Layout) RefreshSelection();
            HandleKeys();

            DrawToolbar();
            if (_library == null)
            {
                EditorGUILayout.BeginVertical(GUILayout.ExpandHeight(true));
                GameCoreEditorUI.EmptyStateFill("No AudioLibrarySO in this project yet.\nCreate one in GameCore > Audio > Sound Manager, then come back.");
                EditorGUILayout.EndVertical();
            }
            else
            {
                EditorGUILayout.BeginVertical(GUILayout.Height(_topHeight));
                GameCoreEditorUI.BeginSplit(_split, GameCoreEditorUI.PaneWidth);
                DrawTree();
                GameCoreEditorUI.SplitDivider(_split);
                DrawSound();
                GameCoreEditorUI.EndSplit();
                EditorGUILayout.EndVertical();
                DrawTopDivider();

                _bottomScroll = EditorGUILayout.BeginScrollView(_bottomScroll, GUILayout.ExpandHeight(true));
                DrawClipEditor();
                EditorGUILayout.EndScrollView();
            }
            DrawStatusBar();

            if (_deferred.Count == 0) return;
            Action[] actions = _deferred.ToArray();
            _deferred.Clear();
            foreach (Action action in actions) action();
            GameCoreEditorUI.Repaint();
        }

        private void HandleKeys()
        {
            Event e = Event.current;
            if (e.type != EventType.KeyDown || EditorGUIUtility.editingTextField || _entry == null) return;
            if (e.keyCode != KeyCode.Space) return;
            TogglePlay();
            e.Use();
        }

        private void DrawToolbar()
        {
            GameCoreEditorUI.BeginToolbar();
            int current = _libraries.IndexOf(_library);
            using (new EditorGUI.DisabledScope(_libraries.Count == 0))
            {
                int picked = EditorGUILayout.Popup(current, _libraryNames, EditorStyles.toolbarPopup, GUILayout.Width(170f));
                if (picked != current && picked >= 0)
                {
                    AudioLibrarySO target = _libraries[picked];
                    Defer(() => SetLibrary(target));
                }
            }
            if (_clip == null) DrawSaveButton(EditorStyles.toolbarButton); // otherwise it sits next to the clip's buttons
            string search = GameCoreEditorUI.SearchField(_search, 90f);
            if (search != _search)
            {
                _search = search;
                SessionState.SetString(Prefs + "Search", search);
            }
            GUILayout.FlexibleSpace();
            if (GameCoreEditorUI.ToolbarButton("Sound Manager", 0f, "Open the list of all sounds: bulk edits, mixer, id constants")) Defer(AudioDashboardTab.OpenInWindow);
            GameCoreEditorUI.EndToolbar();
        }

        private void DrawSaveButton(GUIStyle style)
        {
            if (AudioDashboardTab.SaveButton(_library, style)) SetStatus("Saved " + AssetDatabase.GetAssetPath(_library) + ".");
        }

        // ================================================================ tree: channel > folder of the id > sound

        private void DrawTree()
        {
            _treeScroll = EditorGUILayout.BeginScrollView(_treeScroll, GUILayout.ExpandHeight(true));
            int row = 0;
            foreach (AudioChannel channel in Channels)
            {
                var indices = new List<int>();
                for (int i = 0; i < _library.Entries.Count; i++)
                {
                    AudioClipEntry entry = _library.Entries[i];
                    if (entry != null && entry.Channel == channel && AudioDashboardTab.MatchesSearch(entry, _search)) indices.Add(i);
                }
                if (indices.Count == 0) continue;
                if (!DrawFolder(row++, channel.ToString(), channel.ToString(), indices.Count, 0f, AudioDashboardTab.ChannelColor(channel))) continue;

                indices.Sort((a, b) => string.Compare(_library.Entries[a].Id, _library.Entries[b].Id, StringComparison.OrdinalIgnoreCase));
                foreach (int index in indices)
                    if (FolderOf(_library.Entries[index].Id) == "") DrawSoundRow(row++, index, 16f);

                for (int i = 0; i < indices.Count;)
                {
                    string folder = FolderOf(_library.Entries[indices[i]].Id);
                    int end = i + 1;
                    while (end < indices.Count && FolderOf(_library.Entries[indices[end]].Id) == folder) end++;
                    if (folder != "" && DrawFolder(row++, channel + "/" + folder, folder, end - i, 16f, Color.clear))
                    {
                        for (int k = i; k < end; k++) DrawSoundRow(row++, indices[k], 32f);
                    }
                    i = end;
                }
            }
            if (row == 0) GUILayout.Label("No sound matches.", GameCoreEditorUI.WrapMini);
            EditorGUILayout.EndScrollView();
        }

        private static string FolderOf(string id)
        {
            int slash = id != null ? id.LastIndexOf('/') : -1;
            return slash > 0 ? id.Substring(0, slash) : "";
        }

        private bool DrawFolder(int row, string key, string label, int count, float indent, Color color)
        {
            Rect rect = GameCoreEditorUI.Row(row, false, out bool clicked);
            if (clicked && !_collapsed.Remove(key)) _collapsed.Add(key);
            bool open = !_collapsed.Contains(key) || _search.Length > 0;
            GameCoreEditorUI.TakeLeft(ref rect, indent);
            GUI.Label(GameCoreEditorUI.TakeLeft(ref rect, 16f), open ? "▼" : "►", GameCoreEditorUI.RowLabelMuted);
            GUI.Label(GameCoreEditorUI.TakeRight(ref rect, 34f), count.ToString(), GameCoreEditorUI.RowLabelRight);
            if (color.a > 0f)
            {
                Rect swatch = GameCoreEditorUI.TakeLeft(ref rect, 14f);
                EditorGUI.DrawRect(new Rect(swatch.x + 2f, swatch.y + 6f, 10f, 10f), color);
            }
            GUI.Label(rect, label, GameCoreEditorUI.HeaderLabel);
            return open;
        }

        private void DrawSoundRow(int row, int index, float indent)
        {
            AudioClipEntry entry = _library.Entries[index];
            Rect rect = GameCoreEditorUI.Row(row, index == _entryIndex, out bool clicked);
            GameCoreEditorUI.TakeLeft(ref rect, indent);
            string id = string.IsNullOrEmpty(entry.Id) ? "(no id)" : entry.Id.Substring(FolderOf(entry.Id).Length).TrimStart('/');
            GUI.Label(rect, id, GameCoreEditorUI.RowLabel);
            if (clicked && index != _entryIndex) Defer(() => SelectEntry(index, 0));
        }

        // ================================================================ the selected sound: clips / overall

        private void DrawSound()
        {
            if (_entry == null)
            {
                GameCoreEditorUI.EmptyStateFill("This library has no sounds yet. Add clips in the Sound Manager.");
                return;
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("◄", "Previous sound"), GUILayout.Width(24f))) Defer(() => SelectEntry(Mathf.Max(0, _entryIndex - 1), 0));
            if (GUILayout.Button(new GUIContent("►", "Next sound"), GUILayout.Width(24f))) Defer(() => SelectEntry(_entryIndex + 1, 0));
            GUILayout.Label(string.IsNullOrEmpty(_entry.Id) ? "(no id)" : _entry.Id, GameCoreEditorUI.Title, GUILayout.MinWidth(40f), GUILayout.ExpandWidth(true));
            int page = GUILayout.Toolbar(_overallPage ? 1 : 0, new[] { "Clips", "Overall" }, GUILayout.Width(150f));
            EditorGUILayout.EndHorizontal();
            if (page == 1 != _overallPage)
            {
                _overallPage = page == 1;
                GUIUtility.ExitGUI();
            }

            if (_overallPage) DrawOverall();
            else DrawClipList();
        }

        private struct ClipColumns
        {
            public Rect Play, Wave, Clip, Weight, Volume, Index, Up, Down, Remove;
        }

        private ClipColumns Slice(Rect rect)
        {
            var c = new ClipColumns();
            c.Play = GameCoreEditorUI.TakeLeft(ref rect, 30f);
            c.Remove = GameCoreEditorUI.TakeRight(ref rect, 24f);
            c.Down = GameCoreEditorUI.TakeRight(ref rect, 22f);
            c.Up = GameCoreEditorUI.TakeRight(ref rect, 22f);
            c.Index = GameCoreEditorUI.TakeRight(ref rect, 26f);
            c.Volume = GameCoreEditorUI.TakeRight(ref rect, rect.width > 320f ? 110f : 60f);
            if (_entry.ClipPlayMode == AudioClipPlayMode.WeightedRandom) c.Weight = GameCoreEditorUI.TakeRight(ref rect, 52f);
            c.Wave = GameCoreEditorUI.TakeLeft(ref rect, rect.width > 240f ? 90f : 50f);
            c.Clip = rect;
            return c;
        }

        private void DrawClipList()
        {
            Rect header = GameCoreEditorUI.HeaderRow();
            ClipColumns h = Slice(header);
            Rect modeRect = GameCoreEditorUI.Inset(new Rect(h.Play.x, header.y, h.Clip.xMax - h.Play.x, header.height), 2f, 1f);
            GUI.Label(GameCoreEditorUI.TakeLeft(ref modeRect, 64f), new GUIContent("Play mode", "Which clip is played when the sound has more than one"), GameCoreEditorUI.HeaderLabel);
            modeRect.width = Mathf.Min(modeRect.width, 150f);
            EditorGUI.BeginChangeCheck();
            int mode = EditorGUI.Popup(modeRect, (int)_entry.ClipPlayMode, PlayModeNames, EditorStyles.miniPullDown);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_library, "Change Clip Play Mode");
                _entry.ClipPlayMode = (AudioClipPlayMode)mode;
                AudioDashboardTab.MarkDirty(_library);
            }
            if (h.Weight.width > 0f) GUI.Label(h.Weight, "Weight", GameCoreEditorUI.HeaderLabel);
            GUI.Label(h.Volume, "Volume", GameCoreEditorUI.HeaderLabel);
            GUI.Label(h.Index, "#", GameCoreEditorUI.HeaderLabel);

            _clipScroll = EditorGUILayout.BeginScrollView(_clipScroll, GUILayout.ExpandHeight(true));
            for (int i = 0; i < _clips.Count; i++) DrawClipRow(i);
            if (_keyMode) DrawKeyRow();
            else if (_clips.Count == 0)
                GUILayout.Label(string.IsNullOrEmpty(_entry.AddressablesKey)
                    ? "No clip yet. Drop AudioClips here or press ＋."
                    : "This sound is loaded by its Addressables key. Clip settings need a clip that is assigned directly.", GameCoreEditorUI.WrapMini);
            EditorGUILayout.EndScrollView();
            HandleDrop(GUILayoutUtility.GetLastRect());

            EditorGUILayout.BeginHorizontal();
            bool playing = AudioPreviewPlayer.IsPlayingAny;
            using (new EditorGUI.DisabledScope(_clip == null && !playing))
            {
                if (GUILayout.Button(new GUIContent(playing ? "■ Stop" : "▶ Play", "Play the selected clip (Space)"), GUILayout.Width(64f))) TogglePlay();
            }
            bool loop = GUILayout.Toggle(_loopPreview, new GUIContent("Loop", "Loop the preview. Does not change the sound's own Loop setting."), "Button", GUILayout.Width(48f));
            if (loop != _loopPreview)
            {
                _loopPreview = loop;
                AudioPreviewPlayer.SetLoop(loop);
            }
            using (new EditorGUI.DisabledScope(_keyMode || _clips.Count < 2))
            {
                if (GUILayout.Button(new GUIContent("▶ All", "Play every clip one after another"), GUILayout.Width(48f)))
                {
                    AudioPreviewPlayer.RepaintCallback = GameCoreEditorUI.RepaintHost;
                    AudioPreviewPlayer.PlaySequence(_clips, _entry.DefaultVolume, _entry.Pitch, EditOf);
                }
                if (GUILayout.Button(new GUIContent("▶ Next pick", "Let the play mode choose the clip, like the game does"), GUILayout.Width(84f)))
                {
                    AudioClip pick = _entry.PickDirectOrVariationClip();
                    int slot = _clips.IndexOf(pick);
                    Defer(() =>
                    {
                        if (slot >= 0) SelectSlot(slot);
                        Play(pick);
                    });
                }
            }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(new GUIContent("＋", "Add a clip slot"), GUILayout.Width(26f)))
                Defer(() =>
                {
                    // A single empty slot cannot be stored, so an empty sound gets its first clip through the picker or a drop.
                    if (_clips.Count == 0) EditorGUIUtility.ShowObjectPicker<AudioClip>(null, false, "", PickerId);
                    else ChangeClips("Add Clip", list => list.Add(null));
                });
            EditorGUILayout.EndHorizontal();
            HandlePicker();
        }

        private const int PickerId = 0x47434145;

        private void HandlePicker()
        {
            Event e = Event.current;
            if (e.type != EventType.ExecuteCommand || e.commandName != "ObjectSelectorClosed" || EditorGUIUtility.GetObjectPickerControlID() != PickerId) return;
            if (EditorGUIUtility.GetObjectPickerObject() is AudioClip picked) Defer(() => ChangeClips("Add Clip", list => list.Add(picked)));
            e.Use();
        }

        private void DrawClipRow(int slot)
        {
            AudioClip clip = _clips[slot];
            Rect rect = GUILayoutUtility.GetRect(10f, ClipRowHeight, GUILayout.ExpandWidth(true));
            Event e = Event.current;
            if (e.type == EventType.Repaint)
            {
                if (slot == _slot) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowSelected);
                else if ((slot & 1) == 1) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowZebra);
            }
            // Select on any press inside the row, without eating the event, so the controls below still get it.
            if (e.type == EventType.MouseDown && e.button == 0 && rect.Contains(e.mousePosition) && slot != _slot) Defer(() => SelectSlot(slot));

            ClipColumns c = Slice(rect);
            bool playing = IsPlaying(clip);
            using (new EditorGUI.DisabledScope(clip == null))
            {
                if (GUI.Button(GameCoreEditorUI.Inset(c.Play, 3f, 6f), playing ? "■" : "▶"))
                {
                    if (playing) AudioPreviewPlayer.Stop();
                    else Play(clip);
                }
            }

            Rect wave = GameCoreEditorUI.Inset(c.Wave, 2f, 3f);
            if (e.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(wave, new Color(0.11f, 0.11f, 0.11f));
                if (clip != null)
                {
                    GUI.DrawTexture(wave, AudioWaveform.Get(clip).Thumbnail(WaveColor), ScaleMode.StretchToFill);
                    if (playing) EditorGUI.DrawRect(new Rect(wave.x + wave.width * AudioPreviewPlayer.Progress01, wave.y, 1f, wave.height), Color.white);
                }
            }

            EditorGUI.BeginChangeCheck();
            var picked = (AudioClip)EditorGUI.ObjectField(new Rect(c.Clip.x + 4f, c.Clip.y + 8f, c.Clip.width - 8f, 18f), clip, typeof(AudioClip), false);
            if (EditorGUI.EndChangeCheck()) Defer(() => ChangeClips("Assign Clip", list => list[slot] = picked));

            AudioClipEdit stored = _entry.GetClipEdit(clip);
            using (new EditorGUI.DisabledScope(clip == null))
            {
                if (c.Weight.width > 0f)
                {
                    EditorGUI.BeginChangeCheck();
                    int weight = EditorGUI.IntField(new Rect(c.Weight.x + 4f, c.Weight.y + 8f, c.Weight.width - 8f, 18f), stored != null ? stored.Weight : 1);
                    if (EditorGUI.EndChangeCheck()) ChangeRow(slot, "Change Clip Weight", edit => edit.Weight = Mathf.Max(0, weight));
                }
                EditorGUI.BeginChangeCheck();
                float volume = GUI.HorizontalSlider(new Rect(c.Volume.x + 4f, c.Volume.y + 9f, c.Volume.width - 10f, 16f), stored != null ? stored.Volume : 1f, 0f, 1f);
                if (EditorGUI.EndChangeCheck()) ChangeRow(slot, "Change Clip Volume", edit => edit.Volume = Mathf.Round(volume * 100f) / 100f);
            }

            GUI.Label(c.Index, slot.ToString(), GameCoreEditorUI.RowLabelMuted);
            using (new EditorGUI.DisabledScope(slot == 0))
                if (GUI.Button(GameCoreEditorUI.Inset(c.Up, 1f, 8f), "▲", EditorStyles.miniButton)) Defer(() => MoveClip(slot, slot - 1));
            using (new EditorGUI.DisabledScope(slot == _clips.Count - 1))
                if (GUI.Button(GameCoreEditorUI.Inset(c.Down, 1f, 8f), "▼", EditorStyles.miniButton)) Defer(() => MoveClip(slot, slot + 1));
            if (GUI.Button(GameCoreEditorUI.Inset(c.Remove, 1f, 8f), new GUIContent("−", "Remove this clip and its settings from the sound"), EditorStyles.miniButton))
                Defer(() => ChangeClips("Remove Clip", list => list.RemoveAt(slot)));
        }

        /// <summary>Changes the settings of a clip in the list, which may not be the one open in the clip editor yet.</summary>
        private void ChangeRow(int slot, string undoName, Action<AudioClipEdit> change)
        {
            AudioClip clip = _clips[slot];
            if (clip == _clip)
            {
                BeginEdit(undoName);
                change(_edit);
                return;
            }
            Undo.RecordObject(_library, undoName);
            AudioClipEdit edit = _entry.GetClipEdit(clip);
            if (edit == null)
            {
                edit = new AudioClipEdit { Clip = clip };
                if (_entry.ClipEdits == null) _entry.ClipEdits = new List<AudioClipEdit>();
                _entry.ClipEdits.Add(edit);
            }
            change(edit);
            AudioDashboardTab.MarkDirty(_library);
        }

        private void MoveClip(int from, int to)
        {
            ChangeClips("Reorder Clips", list =>
            {
                AudioClip clip = list[from];
                list.RemoveAt(from);
                list.Insert(to, clip);
            });
            SelectSlot(to);
        }

        private void HandleDrop(Rect area)
        {
            Event e = Event.current;
            if ((e.type != EventType.DragUpdated && e.type != EventType.DragPerform) || !area.Contains(e.mousePosition)) return;
            List<AudioClip> dropped = AudioDashboardTab.CollectClips(DragAndDrop.objectReferences);
            if (dropped.Count == 0) return;
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                Defer(() => ChangeClips("Add Clips", list => list.AddRange(dropped)));
            }
            e.Use();
        }

        private static readonly string[] OverallFields =
        {
            "Id", "Channel", "AddressablesKey", "DefaultVolume", "VolumeVariance", "Pitch", "PitchVariance", "CooldownSeconds", "MaxPolyphony", "VoiceSteal",
            "Loop", "LoopCrossfadeSeconds", "IntroClip", "OutroClip", "DuckChannels", "DuckVolume", "DuckFadeSeconds", "SpatialBlend", "MinDistance", "MaxDistance", "RolloffMode", "DopplerLevel"
        };

        private void DrawOverall()
        {
            _clipScroll = EditorGUILayout.BeginScrollView(_clipScroll, GUILayout.ExpandHeight(true));
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 150f;
            _serialized.Update();
            SerializedProperty entry = _serialized.FindProperty("Entries").GetArrayElementAtIndex(_entryIndex);
            foreach (string field in OverallFields)
            {
                using (new EditorGUI.DisabledScope(field == "LoopCrossfadeSeconds" && !_entry.Loop && _entry.Channel != AudioChannel.Music))
                    EditorGUILayout.PropertyField(entry.FindPropertyRelative(field));
            }
            if (_serialized.ApplyModifiedProperties())
            {
                AudioDashboardTab.MarkDirty(_library);
                AudioPreviewPlayer.SetVolume(_entry.DefaultVolume);
                AudioPreviewPlayer.SetPitch(_entry.Pitch);
            }
            EditorGUIUtility.labelWidth = labelWidth;
            EditorGUILayout.EndScrollView();
        }

        private void DrawTopDivider()
        {
            Rect line = GUILayoutUtility.GetRect(1f, 5f, GUILayout.ExpandWidth(true));
            EditorGUIUtility.AddCursorRect(line, MouseCursor.ResizeVertical);
            Event e = Event.current;
            if (e.type == EventType.Repaint) EditorGUI.DrawRect(new Rect(line.x, line.y + 2f, line.width, 1f), GameCoreEditorUI.Line);
            if (e.type == EventType.MouseDown && e.button == 0 && line.Contains(e.mousePosition))
            {
                _draggingTop = true;
                e.Use();
            }
            else if (_draggingTop && e.type == EventType.MouseDrag)
            {
                _topHeight = Mathf.Max(MinTopHeight, _topHeight + e.delta.y);
                e.Use();
                GameCoreEditorUI.Repaint();
            }
            else if (_draggingTop && e.rawType == EventType.MouseUp)
            {
                _draggingTop = false;
            }
        }

        private void DrawStatusBar()
        {
            string right = _library == null ? "" : _library.Entries.Count + " sounds";
            bool recent = _status.Length > 0 && EditorApplication.timeSinceStartup - _statusTime < 12.0;
            if (recent) GameCoreEditorUI.StatusBar(_status, right, _statusType);
            else GameCoreEditorUI.StatusBar(_library != null && EditorUtility.IsDirty(_library)
                ? "Unsaved changes. Press Save (or Ctrl+S) to write them to " + AssetDatabase.GetAssetPath(_library) + "."
                : "Space: play / stop.  Click the waveform: play from there.  Ctrl + wheel: zoom.", right);
        }

        // ================================================================ save as new clip

        private void BakeClip()
        {
            if (_clip == null) return;
            string sourcePath = AssetDatabase.GetAssetPath(_clip);
            string folder = string.IsNullOrEmpty(sourcePath) ? "Assets" : Path.GetDirectoryName(sourcePath);
            string path = EditorUtility.SaveFilePanelInProject("Save as new clip", _clip.name + "_edited", "wav", "Where should the new clip be saved?", folder);
            if (string.IsNullOrEmpty(path)) return;

            AudioPreviewPlayer.Stop();
            AudioClip baked;
            try
            {
                baked = AudioClipProcessor.Bake(_clip, _edit, _bake, path);
            }
            catch (Exception ex)
            {
                SetStatus("Could not save the clip: " + ex.Message, MessageType.Error);
                return;
            }
            if (baked == null)
            {
                SetStatus("Wrote " + path + ", but Unity could not import it. See the Console.", MessageType.Error);
                return;
            }

            EditorGUIUtility.PingObject(baked);
            SetStatus("Saved " + path + ".");
            if (_keyMode) return; // a sound loaded by key keeps loading by key
            string effects = _edit.HasEffects ? " Effects are not part of the file and stay active on the new clip." : "";
            if (!EditorUtility.DisplayDialog("Use the new clip?",
                    "Use '" + baked.name + "' in '" + _entry.Id + "' instead of '" + _clip.name + "'? Its trim, fades and other rendered settings are reset." + effects,
                    "Use new clip", "Keep original")) return;
            Undo.RecordObject(_library, "Use Saved Clip");
            ReplaceWithBaked(_entry, _slot, baked);
            AudioDashboardTab.MarkDirty(_library);
            RefreshSelection();
        }

        // ================================================================ menu

        [MenuItem("GameCore/Audio/Audio Editor (Hub)", false, 23)]
        private static void OpenInHub() => GameCoreDashboardWindow.Open("core.audio.editor");

        [MenuItem("GameCore/Audio/Audio Editor (Window)", false, 24)]
        private static void OpenInWindow() => GameCoreToolWindow.Open<AudioEditorTab>("GameCore Audio Editor", new Vector2(760f, 560f));
    }
}
#endif
