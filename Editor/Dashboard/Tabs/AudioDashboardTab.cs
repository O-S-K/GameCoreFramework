#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using GameCore.Abstractions;
using GameCore.Audio;
using GameCore.Editor.AudioTools;
using GameCore.Kernel;
using UnityEditor;
using UnityEngine;
using UnityEngine.Audio;
using Object = UnityEngine.Object;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// Sound manager: edits every AudioLibrarySO of the project (entries grouped by channel, inline detail editor,
    /// Edit Mode preview, mixer binding, id-constants generator) and, in Play Mode, drives the running audio service
    /// (volumes, mutes, the voices playing right now).
    /// </summary>
    public sealed class AudioDashboardTab : IGameCoreDashboardTab, IGameCoreFillTab
    {
        private const string Prefs = "GameCore.Audio.";
        private const string LibraryGuidKey = Prefs + "LibraryGuid";
        private const float LongClipSeconds = 20f;

        private static readonly AudioChannel[] Channels = (AudioChannel[])Enum.GetValues(typeof(AudioChannel));
        private static readonly string[] ChannelNames = Enum.GetNames(typeof(AudioChannel));
        private static readonly string[] AudioExtensions = { ".wav", ".mp3", ".ogg", ".aiff", ".aif" };

        private struct Columns
        {
            public Rect Arrow, Play, Id, Channel, Clip, Volume, Problem, Delete;
            public bool ShowClip;
        }

        // ---- library + view state
        private readonly List<AudioLibrarySO> _libraries = new List<AudioLibrarySO>();
        private string[] _libraryNames = Array.Empty<string>();
        private AudioLibrarySO _library;
        private SerializedObject _librarySerialized;
        private readonly List<int> _view = new List<int>();
        private readonly List<string> _problems = new List<string>();
        private string[] _entryProblems = Array.Empty<string>();
        private readonly int[] _channelCounts = new int[Channels.Length];
        private int _problemEntryCount;
        private readonly HashSet<int> _selected = new HashSet<int>();
        private readonly HashSet<int> _expanded = new HashSet<int>();
        private int _anchor = -1;
        private readonly List<Action> _deferred = new List<Action>();
        private readonly Dictionary<AudioClip, string> _clipInfo = new Dictionary<AudioClip, string>();

        // ---- ui state
        private readonly SplitState _split = new SplitState(220f) { MinLeft = 180f, MinRight = 300f };
        private float _savedSplit;
        private float _mainWidth = 400f;
        private string _search = "";
        private int _channelFilter = -1;
        private bool _problemsOnly;
        private int _sortColumn;
        private bool _sortAsc = true;
        private Vector2 _listScroll, _sidebarScroll, _voiceScroll;
        private bool _mixerFoldout, _genFoldout, _liveFoldout = true;
        private string _status = "";
        private MessageType _statusType;
        private double _statusTime;
        private string _focusControl;
        private int _selectedClipCount;
        private Vector2 _menuScreenPos;
        private List<int> _volumePopupTargets;

        // ---- generator
        private string _genPath = AudioIdGenerator.DefaultOutputPath;
        private string _genNamespace = "";
        private string _genClass = AudioIdGenerator.DefaultClassName;
        private string _genSummary = "";
        private bool _genFileExists;

        // ---- preview / scene / live
        private int _previewIndex = -1;
        private AudioLibrarySO _previewLibrary;
        private GameCoreRoot _sceneRoot;
        private AudioLibrarySO _sceneLibrary;
        private double _nextSceneScan;
        private bool _liveVisible;
        private IAudioService _liveAudio;
        private AudioService _liveService;
        private readonly List<AudioVoiceDebugInfo> _voices = new List<AudioVoiceDebugInfo>();

        private static GUIStyle _idLabelStyle, _tagStyle, _glyphButton, _detailBox, _tinyLeft, _tinyCenter, _tinyRight;
        private static Texture _warnIcon;

        public string Id => "core.audio";
        public string Title => "Audio";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 30;

        public string BadgeText
        {
            get
            {
                if (_problems.Count > 0) return "WARN " + _problems.Count;
                int count = _library != null && _library.Entries != null ? _library.Entries.Count : 0;
                return count > 0 ? count.ToString() : "";
            }
        }

        // ================================================================ lifecycle

        public void OnEnable()
        {
            _search = SessionState.GetString(Prefs + "Search", "");
            _channelFilter = Mathf.Clamp(EditorPrefs.GetInt(Prefs + "ChannelFilter", -1), -1, Channels.Length - 1);
            _problemsOnly = SessionState.GetBool(Prefs + "ProblemsOnly", false);
            _sortColumn = Mathf.Clamp(EditorPrefs.GetInt(Prefs + "SortColumn", 0), 0, 3);
            _sortAsc = EditorPrefs.GetBool(Prefs + "SortAsc", true);
            _split.LeftWidth = _savedSplit = EditorPrefs.GetFloat(Prefs + "SidebarWidth", 220f);
            _mixerFoldout = EditorPrefs.GetBool(Prefs + "MixerFoldout", false);
            _genFoldout = EditorPrefs.GetBool(Prefs + "GenFoldout", false);
            _liveFoldout = EditorPrefs.GetBool(Prefs + "LiveFoldout", true);

            RefreshLibraries();
            AudioLibrarySO remembered = LoadLastEditedLibrary();
            SetLibrary(remembered != null ? remembered : (_libraries.Count > 0 ? _libraries[0] : null));

            EditorApplication.projectChanged += OnProjectChanged;
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        public void OnDisable()
        {
            EditorApplication.projectChanged -= OnProjectChanged;
            Undo.undoRedoPerformed -= OnUndoRedo;
            EditorPrefs.SetFloat(Prefs + "SidebarWidth", _split.LeftWidth);
            _deferred.Clear();
            AudioPreviewPlayer.Dispose();
        }

        public void OnInspectorUpdate() { }

        private void OnProjectChanged()
        {
            RefreshLibraries();
            _clipInfo.Clear();
            GameCoreEditorUI.Repaint();
        }

        private void OnUndoRedo()
        {
            _clipInfo.Clear();
            GameCoreEditorUI.Repaint();
        }

        public void OnGUI()
        {
            if (Event.current.type == EventType.Layout)
            {
                Rebuild();
                ScanScene();
                RefreshLive();
                RefreshGeneratorSummary();
                _selectedClipCount = Selection.GetFiltered<AudioClip>(SelectionMode.Assets).Length;
            }

            DrawToolbar();
            if (_library == null)
            {
                EditorGUILayout.BeginVertical(GUILayout.ExpandHeight(true));
                GameCoreEditorUI.EmptyStateFill(_libraries.Count == 0
                    ? "No AudioLibrarySO in this project yet.\nPress \"New…\" in the toolbar to create one, then assign it to GameCoreRoot > Audio Library."
                    : "Pick an audio library in the toolbar.");
                EditorGUILayout.EndVertical();
            }
            else
            {
                GameCoreEditorUI.BeginSplit(_split, GameCoreEditorUI.PaneWidth);
                DrawSidebar();
                GameCoreEditorUI.SplitDivider(_split);
                DrawMain();
                GameCoreEditorUI.EndSplit();
                if (!_split.Dragging && !Mathf.Approximately(_split.LeftWidth, _savedSplit))
                {
                    _savedSplit = _split.LeftWidth;
                    EditorPrefs.SetFloat(Prefs + "SidebarWidth", _savedSplit);
                }
            }
            DrawStatusBar();
            RunDeferred();
        }

        private void Defer(Action action) => _deferred.Add(action);

        /// <summary>Runs structural changes after all layout groups are closed, so a row list is never mutated while it is drawn.</summary>
        private void RunDeferred()
        {
            if (_deferred.Count > 0)
            {
                Action[] actions = _deferred.ToArray();
                _deferred.Clear();
                for (int i = 0; i < actions.Length; i++) actions[i]();
                GameCoreEditorUI.Repaint();
            }

            if (_volumePopupTargets != null && Event.current.type != EventType.Layout)
            {
                List<int> targets = _volumePopupTargets;
                _volumePopupTargets = null;
                var anchor = new Rect(GUIUtility.ScreenToGUIPoint(_menuScreenPos), Vector2.one);
                PopupWindow.Show(anchor, new VolumePopup(this, targets));
            }
        }

        private void SetStatus(string message, MessageType type = MessageType.None)
        {
            _status = message ?? "";
            _statusType = type;
            _statusTime = EditorApplication.timeSinceStartup;
            GameCoreEditorUI.Repaint();
        }

        private void Record(string undoName) => Undo.RecordObject(_library, undoName);

        private void Dirty() => MarkDirty(_library);

        internal static void MarkDirty(AudioLibrarySO library)
        {
            EditorUtility.SetDirty(library);
            // Renames and new entries must be playable at once in Play Mode, and settings of removed clips must go.
            library.InvalidateLookups();
            foreach (AudioClipEntry entry in library.Entries) entry?.PruneClipEdits();
        }

        // ================================================================ data

        private void RefreshLibraries()
        {
            _libraries.Clear();
            foreach (string guid in AssetDatabase.FindAssets("t:AudioLibrarySO"))
            {
                var lib = AssetDatabase.LoadAssetAtPath<AudioLibrarySO>(AssetDatabase.GUIDToAssetPath(guid));
                if (lib != null && !_libraries.Contains(lib)) _libraries.Add(lib);
            }
            _libraries.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));

            _libraryNames = new string[_libraries.Count];
            for (int i = 0; i < _libraries.Count; i++)
            {
                string name = _libraries[i].name;
                bool duplicate = false;
                for (int j = 0; j < _libraries.Count && !duplicate; j++)
                    duplicate = j != i && _libraries[j].name == name;
                if (duplicate)
                {
                    string folder = Path.GetFileName(Path.GetDirectoryName(AssetDatabase.GetAssetPath(_libraries[i])) ?? "");
                    name += "  (" + folder + ")";
                }
                _libraryNames[i] = name.Replace('/', '-');
            }
        }

        internal static AudioLibrarySO LoadLastEditedLibrary()
        {
            string guid = EditorPrefs.GetString(LibraryGuidKey, "");
            if (string.IsNullOrEmpty(guid)) return null;
            string path = AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<AudioLibrarySO>(path);
        }

        private static string LibraryGuid(AudioLibrarySO library)
        {
            if (library == null) return "";
            string path = AssetDatabase.GetAssetPath(library);
            return string.IsNullOrEmpty(path) ? "" : AssetDatabase.AssetPathToGUID(path);
        }

        private void SetLibrary(AudioLibrarySO library)
        {
            if (_library != library) AudioPreviewPlayer.Stop();
            _library = library;
            _selected.Clear();
            _expanded.Clear();
            _clipInfo.Clear();
            _anchor = -1;
            _previewIndex = -1;

            string guid = LibraryGuid(library);
            if (!string.IsNullOrEmpty(guid)) EditorPrefs.SetString(LibraryGuidKey, guid);
            _genPath = EditorPrefs.GetString(Prefs + "IdGen.Path." + guid, AudioIdGenerator.DefaultOutputPath);
            _genNamespace = EditorPrefs.GetString(Prefs + "IdGen.Namespace." + guid, "");
            _genClass = EditorPrefs.GetString(Prefs + "IdGen.Class." + guid, AudioIdGenerator.DefaultClassName);
            Rebuild();
        }

        private void Rebuild()
        {
            _view.Clear();
            _problems.Clear();
            _problemEntryCount = 0;
            Array.Clear(_channelCounts, 0, _channelCounts.Length);
            if (_library == null || _library.Entries == null)
            {
                _entryProblems = Array.Empty<string>();
                _selected.Clear();
                _expanded.Clear();
                return;
            }

            List<AudioClipEntry> entries = _library.Entries;
            _entryProblems = FindEntryProblems(_library);
            _problems.AddRange(FindProblems(_library));
            for (int i = 0; i < entries.Count; i++)
            {
                AudioClipEntry entry = entries[i];
                if (entry == null) continue;
                int channel = Array.IndexOf(Channels, entry.Channel);
                if (channel >= 0) _channelCounts[channel]++;
                if (_entryProblems[i] != null) _problemEntryCount++;
                if (_channelFilter >= 0 && channel != _channelFilter) continue;
                if (_problemsOnly && _entryProblems[i] == null) continue;
                if (!MatchesSearch(entry, _search)) continue;
                _view.Add(i);
            }

            if (_sortColumn != 0) _view.Sort(CompareView);
            int count = entries.Count;
            if (_selected.Count > 0) _selected.RemoveWhere(i => i >= count);
            if (_expanded.Count > 0) _expanded.RemoveWhere(i => i >= count);
        }

        private int CompareView(int a, int b)
        {
            AudioClipEntry x = _library.Entries[a], y = _library.Entries[b];
            int result = 0;
            if (_sortColumn == 2) result = ((int)x.Channel).CompareTo((int)y.Channel);
            else if (_sortColumn == 3) result = ClipLength(x).CompareTo(ClipLength(y));
            if (result == 0 && _sortColumn != 3) result = string.Compare(x.Id, y.Id, StringComparison.OrdinalIgnoreCase);
            if (result == 0) return a.CompareTo(b);
            return _sortAsc ? result : -result;
        }

        private static float ClipLength(AudioClipEntry entry)
        {
            AudioClip clip = FirstClip(entry);
            return clip != null ? clip.length : 0f;
        }

        private static AudioClip FirstClip(AudioClipEntry entry)
        {
            if (entry.DirectClip != null) return entry.DirectClip;
            if (entry.Variations != null)
            {
                for (int i = 0; i < entry.Variations.Length; i++)
                    if (entry.Variations[i] != null) return entry.Variations[i];
            }
            return null;
        }

        internal static Color ChannelColor(AudioChannel channel)
        {
            switch (channel)
            {
                case AudioChannel.Music: return new Color(0.52f, 0.38f, 0.78f);
                case AudioChannel.Sfx: return new Color(0.22f, 0.50f, 0.82f);
                case AudioChannel.Ui: return new Color(0.20f, 0.60f, 0.42f);
                case AudioChannel.Ambience: return new Color(0.72f, 0.52f, 0.16f);
                case AudioChannel.Voice: return new Color(0.78f, 0.36f, 0.42f);
                default: return GameCoreEditorUI.Neutral;
            }
        }

        // ================================================================ public logic (unit-testable)

        /// <summary>Problems that make an id unplayable at runtime: no id, duplicate id, or neither a clip nor an Addressables key.</summary>
        public static List<string> FindProblems(AudioLibrarySO library)
        {
            var problems = new List<string>();
            if (library == null || library.Entries == null) return problems;

            var seen = new HashSet<string>();
            int missingId = 0;
            for (int i = 0; i < library.Entries.Count; i++)
            {
                AudioClipEntry entry = library.Entries[i];
                if (entry == null) continue;
                if (string.IsNullOrEmpty(entry.Id))
                {
                    missingId++;
                    continue;
                }
                if (!seen.Add(entry.Id))
                    problems.Add("Duplicate id '" + entry.Id + "': only the last entry with this id is played.");
                if (FirstClip(entry) == null && string.IsNullOrEmpty(entry.AddressablesKey))
                    problems.Add("'" + entry.Id + "' has no AudioClip and no Addressables key.");
            }
            if (missingId > 0)
                problems.Add(missingId + " entr" + (missingId == 1 ? "y has" : "ies have") + " no id and can never be played by key.");
            return problems;
        }

        /// <summary>
        /// Per-entry view of <see cref="FindProblems"/>: an array parallel to <c>library.Entries</c> holding null for a
        /// healthy entry or the problem text. Every entry sharing a duplicated id is flagged.
        /// </summary>
        public static string[] FindEntryProblems(AudioLibrarySO library)
        {
            if (library == null || library.Entries == null) return Array.Empty<string>();
            List<AudioClipEntry> entries = library.Entries;
            var result = new string[entries.Count];
            var counts = new Dictionary<string, int>();
            for (int i = 0; i < entries.Count; i++)
            {
                AudioClipEntry entry = entries[i];
                if (entry == null || string.IsNullOrEmpty(entry.Id)) continue;
                counts.TryGetValue(entry.Id, out int n);
                counts[entry.Id] = n + 1;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                AudioClipEntry entry = entries[i];
                if (entry == null) continue;
                if (string.IsNullOrEmpty(entry.Id))
                {
                    result[i] = "This entry has no id and can never be played by key.";
                    continue;
                }

                string message = null;
                if (counts[entry.Id] > 1)
                    message = "Duplicate id '" + entry.Id + "' (" + counts[entry.Id] + " entries): only the last one is played.";
                if (FirstClip(entry) == null && string.IsNullOrEmpty(entry.AddressablesKey))
                    message = (message == null ? "" : message + "\n") + "No AudioClip and no Addressables key.";
                result[i] = message;
            }
            return result;
        }

        /// <summary>True when the search text is empty or found (case-insensitive) in the id, a clip name or the Addressables key.</summary>
        public static bool MatchesSearch(AudioClipEntry entry, string search)
        {
            if (string.IsNullOrEmpty(search)) return true;
            if (entry == null) return false;
            if (GameCoreEditorUI.Matches(entry.Id, search) || GameCoreEditorUI.Matches(entry.AddressablesKey ?? "", search)) return true;
            if (entry.DirectClip != null && GameCoreEditorUI.Matches(entry.DirectClip.name, search)) return true;
            if (entry.Variations != null)
            {
                for (int i = 0; i < entry.Variations.Length; i++)
                    if (entry.Variations[i] != null && GameCoreEditorUI.Matches(entry.Variations[i].name, search)) return true;
            }
            return false;
        }

        /// <summary>
        /// Appends one entry per clip (id = clip name, made unique with _2, _3 when the id is taken). Clips already
        /// referenced by the library (as clip or variation), nulls and repeats are skipped and counted in
        /// <paramref name="skipped"/>. With no <paramref name="channel"/>, clips longer than 20 s become looping Music
        /// and the rest Sfx. Returns the number of entries added. Registers Undo.
        /// </summary>
        public static int AddClips(AudioLibrarySO library, IEnumerable<AudioClip> clips, AudioChannel? channel, out int skipped)
        {
            skipped = 0;
            if (library == null || clips == null) return 0;
            if (library.Entries == null) library.Entries = new List<AudioClipEntry>();

            var referenced = new HashSet<AudioClip>();
            var ids = new HashSet<string>();
            for (int i = 0; i < library.Entries.Count; i++)
            {
                AudioClipEntry entry = library.Entries[i];
                if (entry == null) continue;
                if (!string.IsNullOrEmpty(entry.Id)) ids.Add(entry.Id);
                if (entry.DirectClip != null) referenced.Add(entry.DirectClip);
                if (entry.Variations == null) continue;
                for (int v = 0; v < entry.Variations.Length; v++)
                    if (entry.Variations[v] != null) referenced.Add(entry.Variations[v]);
            }

            var toAdd = new List<AudioClipEntry>();
            foreach (AudioClip clip in clips)
            {
                if (clip == null) continue;
                if (!referenced.Add(clip))
                {
                    skipped++;
                    continue;
                }

                string id = clip.name;
                for (int n = 2; !ids.Add(id); n++) id = clip.name + "_" + n;
                bool isLong = clip.length > LongClipSeconds;
                AudioChannel resolved = channel ?? (isLong ? AudioChannel.Music : AudioChannel.Sfx);
                toAdd.Add(new AudioClipEntry { Id = id, DirectClip = clip, Channel = resolved, Loop = isLong && resolved == AudioChannel.Music });
            }

            if (toAdd.Count > 0)
            {
                Undo.RecordObject(library, "Add Audio Clips");
                library.Entries.AddRange(toAdd);
                MarkDirty(library);
            }
            return toAdd.Count;
        }

        /// <summary>AudioClips (.wav/.mp3/.ogg/.aiff/.aif) under a project folder ("Assets/..."), recursive, ordered by path.</summary>
        public static List<AudioClip> CollectClipsInFolder(string assetFolder)
        {
            var clips = new List<AudioClip>();
            if (string.IsNullOrEmpty(assetFolder) || !AssetDatabase.IsValidFolder(assetFolder)) return clips;
            var paths = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:AudioClip", new[] { assetFolder }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (Array.IndexOf(AudioExtensions, Path.GetExtension(path).ToLowerInvariant()) >= 0 && !paths.Contains(path))
                    paths.Add(path);
            }
            paths.Sort(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < paths.Count; i++)
            {
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(paths[i]);
                if (clip != null) clips.Add(clip);
            }
            return clips;
        }

        /// <summary>Expands a mixed selection / drag payload: AudioClips are taken as they are, folders are searched recursively.</summary>
        public static List<AudioClip> CollectClips(IEnumerable<Object> objects)
        {
            var clips = new List<AudioClip>();
            if (objects == null) return clips;
            foreach (Object obj in objects)
            {
                if (obj == null) continue;
                if (obj is AudioClip clip)
                {
                    if (!clips.Contains(clip)) clips.Add(clip);
                    continue;
                }
                string path = AssetDatabase.GetAssetPath(obj);
                if (string.IsNullOrEmpty(path) || !AssetDatabase.IsValidFolder(path)) continue;
                foreach (AudioClip found in CollectClipsInFolder(path))
                    if (!clips.Contains(found)) clips.Add(found);
            }
            return clips;
        }

        /// <summary>Asset paths of the AudioClips under <paramref name="assetFolder"/> that no entry of any given library references.</summary>
        public static List<string> FindUnusedClips(string assetFolder, IEnumerable<AudioLibrarySO> libraries)
        {
            var unused = new List<string>();
            if (string.IsNullOrEmpty(assetFolder) || !AssetDatabase.IsValidFolder(assetFolder)) return unused;

            var referenced = new HashSet<string>();
            if (libraries != null)
            {
                foreach (AudioLibrarySO library in libraries)
                {
                    if (library == null || library.Entries == null) continue;
                    for (int i = 0; i < library.Entries.Count; i++)
                    {
                        AudioClipEntry entry = library.Entries[i];
                        if (entry == null) continue;
                        if (entry.DirectClip != null) referenced.Add(AssetDatabase.GetAssetPath(entry.DirectClip));
                        if (entry.Variations == null) continue;
                        for (int v = 0; v < entry.Variations.Length; v++)
                            if (entry.Variations[v] != null) referenced.Add(AssetDatabase.GetAssetPath(entry.Variations[v]));
                    }
                }
            }

            foreach (string guid in AssetDatabase.FindAssets("t:AudioClip", new[] { assetFolder }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!referenced.Contains(path) && !unused.Contains(path)) unused.Add(path);
            }
            unused.Sort(StringComparer.OrdinalIgnoreCase);
            return unused;
        }

        /// <summary>The mixer group whose name equals the channel name (case-insensitive), or null.</summary>
        public static AudioMixerGroup FindGroupForChannel(AudioMixer mixer, AudioChannel channel)
        {
            if (mixer == null) return null;
            string name = channel.ToString();
            for (int pass = 0; pass < 2; pass++)
            {
                AudioMixerGroup[] groups = null;
                try { groups = mixer.FindMatchingGroups(pass == 0 ? string.Empty : name); }
                catch (Exception) { /* fall through to the next query */ }
                if (groups == null) continue;
                for (int i = 0; i < groups.Length; i++)
                    if (groups[i] != null && string.Equals(groups[i].name, name, StringComparison.OrdinalIgnoreCase)) return groups[i];
            }
            return null;
        }

        /// <summary>
        /// Fills <c>ChannelMixers</c> from <c>MasterMixer</c>: every channel with a same-named mixer group gets bound to
        /// it; other bindings are left alone. Returns the channels that were matched. Registers Undo.
        /// </summary>
        public static List<AudioChannel> SyncChannelGroups(AudioLibrarySO library)
        {
            var matched = new List<AudioChannel>();
            if (library == null || library.MasterMixer == null) return matched;
            var found = new AudioMixerGroup[Channels.Length];
            for (int i = 0; i < Channels.Length; i++)
            {
                found[i] = FindGroupForChannel(library.MasterMixer, Channels[i]);
                if (found[i] != null) matched.Add(Channels[i]);
            }
            if (matched.Count == 0) return matched;

            Undo.RecordObject(library, "Sync Channel Mixer Groups");
            for (int i = 0; i < Channels.Length; i++)
                if (found[i] != null) SetMixerGroup(library, Channels[i], found[i]);
            MarkDirty(library);
            return matched;
        }

        /// <summary>Converts an absolute folder path to "Assets/...". Returns null when it is outside this project's Assets folder.</summary>
        public static string AbsoluteToAssetPath(string absolutePath)
        {
            if (string.IsNullOrEmpty(absolutePath)) return null;
            string path = absolutePath.Replace('\\', '/').TrimEnd('/');
            string data = Application.dataPath.Replace('\\', '/').TrimEnd('/');
            if (string.Equals(path, data, StringComparison.OrdinalIgnoreCase)) return "Assets";
            if (path.StartsWith(data + "/", StringComparison.OrdinalIgnoreCase)) return "Assets" + path.Substring(data.Length);
            return null;
        }

        /// <summary>Field-by-field copy of an entry (variations and clip settings are copied, the clips are shared).</summary>
        public static AudioClipEntry CloneEntry(AudioClipEntry source)
        {
            if (source == null) return new AudioClipEntry();
            return new AudioClipEntry
            {
                Id = source.Id,
                DirectClip = source.DirectClip,
                Variations = source.Variations != null ? (AudioClip[])source.Variations.Clone() : null,
                ClipPlayMode = source.ClipPlayMode,
                IntroClip = source.IntroClip,
                OutroClip = source.OutroClip,
                DuckChannels = source.DuckChannels,
                DuckVolume = source.DuckVolume,
                DuckFadeSeconds = source.DuckFadeSeconds,
                ClipEdits = source.ClipEdits != null ? source.ClipEdits.ConvertAll(e => e?.Clone()) : new List<AudioClipEdit>(),
                AddressablesKey = source.AddressablesKey,
                Channel = source.Channel,
                DefaultVolume = source.DefaultVolume,
                VolumeVariance = source.VolumeVariance,
                Pitch = source.Pitch,
                PitchVariance = source.PitchVariance,
                CooldownSeconds = source.CooldownSeconds,
                MaxPolyphony = source.MaxPolyphony,
                VoiceSteal = source.VoiceSteal,
                Loop = source.Loop,
                LoopCrossfadeSeconds = source.LoopCrossfadeSeconds,
                SpatialBlend = source.SpatialBlend,
                MinDistance = source.MinDistance,
                MaxDistance = source.MaxDistance,
                RolloffMode = source.RolloffMode,
                DopplerLevel = source.DopplerLevel
            };
        }

        private static AudioMixerGroup GetMixerGroup(AudioLibrarySO library, AudioChannel channel)
        {
            if (library.ChannelMixers == null) return null;
            for (int i = 0; i < library.ChannelMixers.Count; i++)
                if (library.ChannelMixers[i].Channel == channel) return library.ChannelMixers[i].MixerGroup;
            return null;
        }

        private static void SetMixerGroup(AudioLibrarySO library, AudioChannel channel, AudioMixerGroup group)
        {
            if (library.ChannelMixers == null) library.ChannelMixers = new List<ChannelMixerBinding>();
            var binding = new ChannelMixerBinding { Channel = channel, MixerGroup = group };
            for (int i = 0; i < library.ChannelMixers.Count; i++)
            {
                if (library.ChannelMixers[i].Channel != channel) continue;
                library.ChannelMixers[i] = binding;
                return;
            }
            library.ChannelMixers.Add(binding);
        }

        // ================================================================ toolbar

        private void DrawToolbar()
        {
            bool narrow = GameCoreEditorUI.PaneWidth < 700f;
            GameCoreEditorUI.BeginToolbar();

            int current = _library != null ? _libraries.IndexOf(_library) : -1;
            using (new EditorGUI.DisabledScope(_libraries.Count == 0))
            {
                int picked = EditorGUILayout.Popup(current, _libraryNames, EditorStyles.toolbarPopup, GUILayout.Width(narrow ? 120f : 160f));
                if (picked != current && picked >= 0 && picked < _libraries.Count)
                {
                    AudioLibrarySO target = _libraries[picked];
                    Defer(() => SetLibrary(target));
                }
            }

            if (!narrow)
            {
                var dropped = (AudioLibrarySO)EditorGUILayout.ObjectField(_library, typeof(AudioLibrarySO), false, GUILayout.Width(130f));
                if (dropped != _library)
                    Defer(() =>
                    {
                        RefreshLibraries();
                        SetLibrary(dropped);
                    });
            }

            if (GameCoreEditorUI.ToolbarButton("New…", 0f, "Create a new AudioLibrarySO asset")) Defer(CreateLibrary);
            using (new EditorGUI.DisabledScope(_library == null))
            {
                if (GameCoreEditorUI.ToolbarButton("Ping", 0f, "Show the library asset in the Project window"))
                    EditorGUIUtility.PingObject(_library);
            }
            if (SaveButton(_library, EditorStyles.toolbarButton)) SetStatus("Saved " + AssetDatabase.GetAssetPath(_library) + ".");

            GUILayout.Space(6f);
            string search = GameCoreEditorUI.SearchField(_search, 70f);
            if (search != _search)
            {
                _search = search;
                SessionState.SetString(Prefs + "Search", _search);
            }

            bool problemsOnly = GameCoreEditorUI.ToolbarToggle(_problemsOnly, "Problems " + _problemEntryCount, 0f, "Show only the entries that have a problem");
            if (problemsOnly != _problemsOnly)
            {
                _problemsOnly = problemsOnly;
                SessionState.SetBool(Prefs + "ProblemsOnly", _problemsOnly);
            }

            using (new EditorGUI.DisabledScope(_library == null))
            {
                if (GUILayout.Button("Tools ▾", EditorStyles.toolbarButton, GUILayout.ExpandWidth(false))) ShowToolsMenu();
            }
            GameCoreEditorUI.EndToolbar();
        }

        /// <summary>Button that writes the library to disk. Enabled, tinted and marked with a star while there are unsaved changes.</summary>
        internal static bool SaveButton(AudioLibrarySO library, GUIStyle style)
        {
            bool dirty = library != null && EditorUtility.IsDirty(library);
            var content = new GUIContent(dirty ? "Save *" : "Save", dirty ? "Write the changes to " + AssetDatabase.GetAssetPath(library) : "No unsaved changes");
            Color previous = GUI.backgroundColor;
            if (dirty) GUI.backgroundColor = new Color(0.45f, 0.85f, 0.50f);
            bool clicked;
            using (new EditorGUI.DisabledScope(!dirty)) clicked = GUILayout.Button(content, style, GUILayout.Width(52f));
            GUI.backgroundColor = previous;
            if (!clicked) return false;
            AssetDatabase.SaveAssetIfDirty(library);
            return true;
        }

        private void CreateLibrary()
        {
            string path = EditorUtility.SaveFilePanelInProject("Create Audio Library", "AudioLibrarySO", "asset", "Where should the audio library be saved?");
            if (string.IsNullOrEmpty(path)) return;
            var asset = ScriptableObject.CreateInstance<AudioLibrarySO>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            RefreshLibraries();
            SetLibrary(asset);
            EditorGUIUtility.PingObject(asset);
            SetStatus("Created " + path + ". Assign it to GameCoreRoot > Audio Library to use it in the game.");
        }

        private void ShowToolsMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Set every id to its clip name"), false, SetIdsToClipNames);
            menu.AddItem(new GUIContent("Sort by channel then id"), false, SortByChannelThenId);
            menu.AddItem(new GUIContent("Remove entries with no clip and no key…"), false, RemoveEmptyEntries);
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Find unused AudioClips under a folder…"), false, FindUnusedClipsInFolder);
            menu.ShowAsContext();
        }

        private void SetIdsToClipNames()
        {
            if (_library == null) return;
            List<AudioClipEntry> entries = _library.Entries;
            int count = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                AudioClip clip = entries[i] != null ? FirstClip(entries[i]) : null;
                if (clip != null && entries[i].Id != clip.name) count++;
            }
            if (count == 0)
            {
                SetStatus("Every id already equals its clip name.");
                return;
            }
            if (!EditorUtility.DisplayDialog("Set every id to its clip name",
                    count + " id" + (count == 1 ? "" : "s") + " in '" + _library.name + "' will be replaced by the clip name. " +
                    "Code that plays the old ids must be updated.", "Rename " + count, "Cancel")) return;

            Record("Set Ids To Clip Names");
            for (int i = 0; i < entries.Count; i++)
            {
                AudioClip clip = entries[i] != null ? FirstClip(entries[i]) : null;
                if (clip != null) entries[i].Id = clip.name;
            }
            Dirty();
            SetStatus("Renamed " + count + " id" + (count == 1 ? "" : "s") + " to the clip name.");
        }

        private void SortByChannelThenId()
        {
            if (_library == null) return;
            List<AudioClipEntry> entries = _library.Entries;
            var order = new List<int>(entries.Count);
            for (int i = 0; i < entries.Count; i++) order.Add(i);
            order.Sort((a, b) =>
            {
                AudioClipEntry x = entries[a], y = entries[b];
                if (x == null || y == null) return x == y ? a.CompareTo(b) : (x == null ? 1 : -1);
                int result = ((int)x.Channel).CompareTo((int)y.Channel);
                if (result == 0) result = string.Compare(x.Id, y.Id, StringComparison.OrdinalIgnoreCase);
                return result != 0 ? result : a.CompareTo(b);
            });

            var sorted = new List<AudioClipEntry>(entries.Count);
            for (int i = 0; i < order.Count; i++) sorted.Add(entries[order[i]]);
            AudioPreviewPlayer.Stop();
            Record("Sort Sounds");
            entries.Clear();
            entries.AddRange(sorted);
            Dirty();
            _selected.Clear();
            _expanded.Clear();
            SetSort(0);
            SetStatus("Sorted " + sorted.Count + " entries by channel, then id.");
        }

        private void RemoveEmptyEntries()
        {
            if (_library == null) return;
            var targets = new List<int>();
            for (int i = 0; i < _library.Entries.Count; i++)
            {
                AudioClipEntry entry = _library.Entries[i];
                if (entry == null || (FirstClip(entry) == null && string.IsNullOrEmpty(entry.AddressablesKey))) targets.Add(i);
            }
            if (targets.Count == 0)
            {
                SetStatus("Every entry has a clip or an Addressables key.");
                return;
            }
            if (!EditorUtility.DisplayDialog("Remove empty entries",
                    targets.Count + " entr" + (targets.Count == 1 ? "y" : "ies") + " of '" + _library.name +
                    "' with no AudioClip and no Addressables key will be removed, including their ids and settings.",
                    "Remove " + targets.Count, "Cancel")) return;
            RemoveIndices(targets, "Remove Empty Sounds");
            SetStatus("Removed " + targets.Count + " empty entr" + (targets.Count == 1 ? "y" : "ies") + ".");
        }

        private void FindUnusedClipsInFolder()
        {
            string absolute = EditorUtility.OpenFolderPanel("Find unused AudioClips under…", Application.dataPath, "");
            if (string.IsNullOrEmpty(absolute)) return;
            string folder = AbsoluteToAssetPath(absolute);
            if (folder == null)
            {
                EditorUtility.DisplayDialog("Find unused AudioClips", "Pick a folder inside this project's Assets folder.", "OK");
                return;
            }
            RefreshLibraries();
            List<string> unused = FindUnusedClips(folder, _libraries);
            AudioUnusedClipsWindow.Open(folder, unused, _libraries.Count);
            SetStatus(unused.Count + " unused AudioClip" + (unused.Count == 1 ? "" : "s") + " under " + folder + ".");
        }

        // ================================================================ sidebar

        private void DrawSidebar()
        {
            float previousLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 72f;
            _sidebarScroll = EditorGUILayout.BeginScrollView(_sidebarScroll, GUILayout.ExpandHeight(true));

            int total = _library.Entries != null ? _library.Entries.Count : 0;
            DrawChannelRow(0, -1, "All", total);
            for (int i = 0; i < Channels.Length; i++)
                DrawChannelRow(i + 1, i, ChannelNames[i], _channelCounts[i]);

            GUILayout.Space(6f);
            DrawSceneNote();
            GUILayout.Space(6f);

            using (new EditorGUI.DisabledScope(_selectedClipCount == 0))
            {
                string tooltip = _selectedClipCount == 0
                    ? "Select one or more AudioClips in the Project window first."
                    : "Add the " + _selectedClipCount + " AudioClip(s) selected in the Project window. Id = clip name.";
                if (GUILayout.Button(new GUIContent("＋ Add selected clips", tooltip)))
                    Defer(() => AddClipsAndReport(Selection.GetFiltered<AudioClip>(SelectionMode.Assets), "Added"));
            }
            if (GUILayout.Button(new GUIContent("Import folder…", "Add every .wav / .mp3 / .ogg / .aiff under a folder of this project (recursive).")))
                Defer(ImportFolder);
            GUILayout.Label(_channelFilter >= 0
                ? "New clips go to " + ChannelNames[_channelFilter] + ". You can also drop AudioClips or folders onto the list."
                : "Clips longer than 20 s become looping Music, the rest Sfx. You can also drop AudioClips or folders onto the list.",
                GameCoreEditorUI.WrapMini);

            GUILayout.Space(6f);
            DrawMixerSection();
            GUILayout.Space(4f);
            DrawGeneratorSection();
            GUILayout.Space(6f);

            EditorGUILayout.EndScrollView();
            EditorGUIUtility.labelWidth = previousLabelWidth;
        }

        private void DrawChannelRow(int row, int channelIndex, string label, int count)
        {
            Rect rect = GameCoreEditorUI.Row(row, _channelFilter == channelIndex, out bool clicked);
            Rect swatch = GameCoreEditorUI.TakeLeft(ref rect, 20f);
            Rect countRect = GameCoreEditorUI.TakeRight(ref rect, 44f);
            if (channelIndex >= 0 && Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(new Rect(swatch.x + 6f, swatch.y + 6f, 10f, 10f), ChannelColor(Channels[channelIndex]));
            GUI.Label(rect, label, GameCoreEditorUI.RowLabel);
            GUI.Label(countRect, count.ToString(), GameCoreEditorUI.RowLabelRight);
            if (!clicked) return;
            _channelFilter = channelIndex;
            EditorPrefs.SetInt(Prefs + "ChannelFilter", _channelFilter);
            GameCoreEditorUI.Repaint();
        }

        private void DrawSceneNote()
        {
            if (_sceneRoot == null)
            {
                GUILayout.Label("No GameCoreRoot in the open scene.", GameCoreEditorUI.WrapMini);
            }
            else if (_sceneLibrary == null)
            {
                GUILayout.Label("The scene's GameCoreRoot has no audio library assigned.", GameCoreEditorUI.WrapMini);
                if (GUILayout.Button(new GUIContent("Assign this library", "Set GameCoreRoot > Audio Library to '" + _library.name + "'"), EditorStyles.miniButton))
                    Defer(AssignToSceneRoot);
            }
            else if (_sceneLibrary == _library)
            {
                GUILayout.Label("The scene's GameCoreRoot uses this library.", GameCoreEditorUI.WrapMini);
            }
            else
            {
                GUILayout.Label("The scene's GameCoreRoot uses '" + _sceneLibrary.name + "', not the library shown here.", GameCoreEditorUI.WrapMini);
                AudioLibrarySO target = _sceneLibrary;
                if (GUILayout.Button(new GUIContent("Select", "Edit the library the scene uses"), EditorStyles.miniButton))
                    Defer(() => SetLibrary(target));
            }
        }

        private void ScanScene()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < _nextSceneScan) return;
            _nextSceneScan = now + 1.5;
            _sceneRoot = null;
            _sceneLibrary = null;
            try
            {
                foreach (GameCoreRoot root in Resources.FindObjectsOfTypeAll<GameCoreRoot>())
                {
                    if (root == null || EditorUtility.IsPersistent(root) || !root.gameObject.scene.IsValid()) continue;
                    if ((root.hideFlags & HideFlags.HideAndDontSave) != 0) continue;
                    _sceneRoot = root;
                    break;
                }
                if (_sceneRoot == null) return;
                SerializedProperty property = new SerializedObject(_sceneRoot).FindProperty("_audioLibrary");
                _sceneLibrary = property != null ? property.objectReferenceValue as AudioLibrarySO : null;
            }
            catch (Exception)
            {
                _sceneRoot = null;
                _sceneLibrary = null;
            }
        }

        private void AssignToSceneRoot()
        {
            if (_sceneRoot == null || _library == null) return;
            var serialized = new SerializedObject(_sceneRoot);
            SerializedProperty property = serialized.FindProperty("_audioLibrary");
            if (property == null) return;
            property.objectReferenceValue = _library;
            serialized.ApplyModifiedProperties();
            _nextSceneScan = 0;
            SetStatus("GameCoreRoot now uses '" + _library.name + "'. Save the scene to keep it.");
        }

        private void DrawMixerSection()
        {
            bool open = EditorGUILayout.Foldout(_mixerFoldout, "Mixer", true);
            if (open != _mixerFoldout)
            {
                _mixerFoldout = open;
                EditorPrefs.SetBool(Prefs + "MixerFoldout", open);
            }
            if (!_mixerFoldout) return;

            EditorGUI.BeginChangeCheck();
            var mixer = (AudioMixer)EditorGUILayout.ObjectField("Master", _library.MasterMixer, typeof(AudioMixer), false);
            if (EditorGUI.EndChangeCheck())
            {
                Record("Assign Master Mixer");
                _library.MasterMixer = mixer;
                Dirty();
            }

            using (new EditorGUI.DisabledScope(_library.MasterMixer == null))
            {
                string tooltip = _library.MasterMixer == null
                    ? "Assign the master AudioMixer first."
                    : "Bind each channel to the mixer group with the same name (Music, Sfx, Ui, Ambience, Voice; case-insensitive).";
                if (GUILayout.Button(new GUIContent("Sync channel groups from mixer", tooltip))) Defer(SyncMixer);
            }

            for (int i = 0; i < Channels.Length; i++)
            {
                AudioChannel channel = Channels[i];
                EditorGUI.BeginChangeCheck();
                var group = (AudioMixerGroup)EditorGUILayout.ObjectField(ChannelNames[i], GetMixerGroup(_library, channel), typeof(AudioMixerGroup), false);
                if (!EditorGUI.EndChangeCheck()) continue;
                Record("Assign Channel Mixer Group");
                SetMixerGroup(_library, channel, group);
                Dirty();
            }

            // Voice limits per channel: drawn by Unity so the list gets add / remove / reorder and Undo for free.
            if (_librarySerialized == null || _librarySerialized.targetObject != _library) _librarySerialized = new SerializedObject(_library);
            _librarySerialized.Update();
            EditorGUILayout.PropertyField(_librarySerialized.FindProperty("VoiceLimits"),
                new GUIContent("Voice limits", "At most this many sounds per channel at once. Steal decides who gives way."), true);
            if (_librarySerialized.ApplyModifiedProperties()) Dirty();
        }

        private void SyncMixer()
        {
            List<AudioChannel> matched = SyncChannelGroups(_library);
            if (matched.Count == 0)
            {
                SetStatus("No mixer group is named like a channel (Music, Sfx, Ui, Ambience, Voice).", MessageType.Warning);
                return;
            }
            var missing = new List<string>();
            for (int i = 0; i < Channels.Length; i++)
                if (!matched.Contains(Channels[i])) missing.Add(ChannelNames[i]);
            SetStatus("Matched " + string.Join(", ", matched) + (missing.Count > 0 ? ". No group for " + string.Join(", ", missing) + "." : "."),
                missing.Count > 0 ? MessageType.Warning : MessageType.None);
        }

        private void DrawGeneratorSection()
        {
            bool open = EditorGUILayout.Foldout(_genFoldout, "Generate ID constants", true);
            if (open != _genFoldout)
            {
                _genFoldout = open;
                EditorPrefs.SetBool(Prefs + "GenFoldout", open);
            }
            if (!_genFoldout) return;

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.BeginHorizontal();
            _genPath = EditorGUILayout.TextField(new GUIContent("Output", "Project-relative path of the generated .cs file"), _genPath);
            bool browse = GUILayout.Button(new GUIContent("…", "Choose the output file"), EditorStyles.miniButton, GUILayout.Width(22f));
            EditorGUILayout.EndHorizontal();
            _genNamespace = EditorGUILayout.TextField(new GUIContent("Namespace", "Leave empty to put the class in the global namespace"), _genNamespace);
            _genClass = EditorGUILayout.TextField(new GUIContent("Class", "Name of the generated static class"), _genClass);
            if (EditorGUI.EndChangeCheck()) SaveGeneratorPrefs();
            if (browse) Defer(BrowseGeneratorPath);

            GUILayout.Label(_genSummary, GameCoreEditorUI.WrapMini);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Generate", "Write the constants class: Core.Audio.Play(" + _genClass + ".UiClick)"))) Defer(GenerateIds);
            using (new EditorGUI.DisabledScope(!_genFileExists))
            {
                if (GUILayout.Button(new GUIContent("Open", _genFileExists ? "Open the generated file" : "Generate the file first.")))
                    AssetDatabase.OpenAsset(AssetDatabase.LoadAssetAtPath<Object>(_genPath));
                if (GUILayout.Button(new GUIContent("Reveal", _genFileExists ? "Show the file in the file browser" : "Generate the file first.")))
                    EditorUtility.RevealInFinder(_genPath);
            }
            EditorGUILayout.EndHorizontal();
        }

        private void RefreshGeneratorSummary()
        {
            if (!_genFoldout || _library == null) return;
            List<string> ids = CollectIds(_library);
            int constants = AudioIdGenerator.BuildConstants(ids, _genClass).Count;
            int collisions = AudioIdGenerator.FindIdentifierCollisions(ids).Count;
            _genSummary = constants + " constant" + (constants == 1 ? "" : "s") +
                          (collisions > 0 ? ", " + collisions + " name collision" + (collisions == 1 ? "" : "s") + " (resolved with _2, _3 …)." : ".");
            try { _genFileExists = !string.IsNullOrEmpty(_genPath) && File.Exists(_genPath); }
            catch (Exception) { _genFileExists = false; }
        }

        /// <summary>Non-empty ids of a library in entry order (duplicates included).</summary>
        public static List<string> CollectIds(AudioLibrarySO library)
        {
            var ids = new List<string>();
            if (library == null || library.Entries == null) return ids;
            for (int i = 0; i < library.Entries.Count; i++)
                if (library.Entries[i] != null && !string.IsNullOrEmpty(library.Entries[i].Id)) ids.Add(library.Entries[i].Id);
            return ids;
        }

        private void SaveGeneratorPrefs()
        {
            string guid = LibraryGuid(_library);
            EditorPrefs.SetString(Prefs + "IdGen.Path." + guid, _genPath ?? "");
            EditorPrefs.SetString(Prefs + "IdGen.Namespace." + guid, _genNamespace ?? "");
            EditorPrefs.SetString(Prefs + "IdGen.Class." + guid, _genClass ?? "");
        }

        private void BrowseGeneratorPath()
        {
            string className = string.IsNullOrEmpty(_genClass) ? AudioIdGenerator.DefaultClassName : _genClass;
            string path = EditorUtility.SaveFilePanelInProject("Generated id constants", className, "cs", "Where should the constants class be written?");
            if (string.IsNullOrEmpty(path)) return;
            _genPath = path;
            SaveGeneratorPrefs();
            GUI.FocusControl(null);
        }

        private void GenerateIds()
        {
            string path = (_genPath ?? "").Trim().Replace('\\', '/');
            string ns = (_genNamespace ?? "").Trim();
            string className = (_genClass ?? "").Trim();
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) || !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Output must be a .cs file under Assets/, for example " + AudioIdGenerator.DefaultOutputPath + ".", MessageType.Error);
                return;
            }
            if (!AudioIdGenerator.IsValidIdentifier(className))
            {
                SetStatus("'" + className + "' is not a valid C# class name.", MessageType.Error);
                return;
            }
            if (!AudioIdGenerator.IsValidNamespace(ns))
            {
                SetStatus("'" + ns + "' is not a valid C# namespace.", MessageType.Error);
                return;
            }

            if (File.Exists(path) && !AudioIdGenerator.IsGeneratedFile(path) &&
                !EditorUtility.DisplayDialog("Overwrite file?",
                    path + " was not generated by this tool. Generating replaces its whole content.", "Overwrite", "Cancel"))
                return;

            List<string> ids = CollectIds(_library);
            try
            {
                AudioIdGenerator.WriteFile(path, AudioIdGenerator.BuildSource(ids, ns, className));
                _genPath = path;
                SaveGeneratorPrefs();
                SetStatus("Generated " + AudioIdGenerator.BuildConstants(ids, className).Count + " constants in " + path + ".");
            }
            catch (Exception ex)
            {
                SetStatus("Could not write " + path + ": " + ex.Message, MessageType.Error);
            }
        }

        // ================================================================ main list

        private void DrawMain()
        {
            _mainWidth = Mathf.Max(200f, GameCoreEditorUI.PaneWidth - _split.LeftWidth - 1f);
            if (_liveVisible) DrawLivePanel();
            DrawHeader();

            Rect listRect;
            if (_view.Count == 0)
            {
                EditorGUILayout.BeginVertical(GUILayout.ExpandHeight(true));
                bool empty = _library.Entries == null || _library.Entries.Count == 0;
                GameCoreEditorUI.EmptyStateFill(empty
                    ? "This library is empty.\nSelect AudioClips in the Project window and press \"＋ Add selected clips\", " +
                      "drop clips or folders here, or press \"＋ Add new sound\"."
                    : "No entry matches the search, channel or problems filter.");
                EditorGUILayout.EndVertical();
                listRect = GUILayoutUtility.GetLastRect();
            }
            else
            {
                _listScroll = EditorGUILayout.BeginScrollView(_listScroll, GUILayout.ExpandHeight(true));
                List<AudioClipEntry> entries = _library.Entries;
                for (int row = 0; row < _view.Count; row++)
                {
                    int index = _view[row];
                    if (index >= entries.Count || entries[index] == null) continue;
                    DrawRow(row, index, entries[index]);
                    if (_expanded.Contains(index)) DrawDetail(index, entries[index]);
                }
                EditorGUILayout.EndScrollView();
                listRect = GUILayoutUtility.GetLastRect();
            }
            HandleDrop(listRect);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("＋ Add new sound", "Append an empty entry and edit its id"), GUILayout.Width(140f), GUILayout.Height(20f)))
                Defer(AddNewSound);
            Rect hint = GUILayoutUtility.GetRect(10f, 20f, GUILayout.ExpandWidth(true));
            GUI.Label(hint, _selected.Count > 1 ? _selected.Count + " selected. Right-click for bulk actions." : "Ctrl / Shift click selects several rows.",
                GameCoreEditorUI.RowLabelMuted);
            EditorGUILayout.EndHorizontal();

            if (_focusControl != null && Event.current.type == EventType.Repaint)
            {
                EditorGUI.FocusTextInControl(_focusControl);
                _focusControl = null;
                GameCoreEditorUI.Repaint();
            }
        }

        private static Columns Slice(Rect rect)
        {
            var c = new Columns();
            c.Arrow = GameCoreEditorUI.TakeLeft(ref rect, 16f);
            c.Play = GameCoreEditorUI.TakeLeft(ref rect, 26f);
            c.Delete = GameCoreEditorUI.TakeRight(ref rect, 22f);
            c.Problem = GameCoreEditorUI.TakeRight(ref rect, 20f);
            c.Volume = GameCoreEditorUI.TakeRight(ref rect, GameCoreEditorUI.PaneWidth < 700f ? 60f : 96f);
            c.ShowClip = GameCoreEditorUI.PaneWidth >= 760f;
            if (c.ShowClip) c.Clip = GameCoreEditorUI.TakeRight(ref rect, Mathf.Clamp(rect.width * 0.4f, 110f, 220f));
            c.Channel = GameCoreEditorUI.TakeRight(ref rect, 78f);
            c.Id = rect;
            return c;
        }

        private void DrawHeader()
        {
            Rect header = GameCoreEditorUI.HeaderRow();
            header.width -= GUI.skin.verticalScrollbar.fixedWidth;
            Columns c = Slice(header);
            var reset = new Rect(c.Arrow.x, c.Arrow.y, c.Arrow.width + c.Play.width, c.Arrow.height);
            if (GUI.Button(reset, new GUIContent("#", "Show the entries in library order"), GameCoreEditorUI.HeaderLabel)) SetSort(0);
            if (GameCoreEditorUI.SortHeader(c.Id, "Id", _sortColumn == 1, _sortAsc)) SetSort(1);
            if (GameCoreEditorUI.SortHeader(c.Channel, "Channel", _sortColumn == 2, _sortAsc)) SetSort(2);
            if (c.ShowClip && GameCoreEditorUI.SortHeader(c.Clip, "Clip (length)", _sortColumn == 3, _sortAsc)) SetSort(3);
            GUI.Label(c.Volume, "Volume", GameCoreEditorUI.HeaderLabel);
        }

        private void SetSort(int column)
        {
            _sortAsc = column != _sortColumn || column == 0 || !_sortAsc;
            _sortColumn = column;
            EditorPrefs.SetInt(Prefs + "SortColumn", _sortColumn);
            EditorPrefs.SetBool(Prefs + "SortAsc", _sortAsc);
            GameCoreEditorUI.Repaint();
        }

        private static Rect RowRect(int row, bool selected)
        {
            Rect rect = GUILayoutUtility.GetRect(10f, GameCoreEditorUI.RowHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return rect;
            if (selected) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowSelected);
            else if (rect.Contains(Event.current.mousePosition)) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowHover);
            else if ((row & 1) == 1) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowZebra);
            return rect;
        }

        private static string IdControlName(int index) => "GameCore.Audio.Id." + index;

        private void DrawRow(int row, int index, AudioClipEntry entry)
        {
            // Not GameCoreEditorUI.Row: that helper consumes the mouse-down, which would starve the inline controls.
            bool selected = _selected.Contains(index);
            Rect rect = RowRect(row, selected);
            Event e = Event.current;
            if (e.type == EventType.MouseDown && rect.Contains(e.mousePosition))
            {
                if (e.button == 1)
                {
                    if (!selected) SelectOnly(index);
                    _menuScreenPos = GUIUtility.GUIToScreenPoint(e.mousePosition);
                    ShowRowMenu(index);
                    e.Use();
                }
                else if (e.button == 0)
                {
                    ClickSelect(index, row, e);
                    selected = _selected.Contains(index);
                }
            }

            Columns c = Slice(rect);
            bool expanded = _expanded.Contains(index);
            if (EditorGUI.Foldout(c.Arrow, expanded, GUIContent.none, true) != expanded)
                Defer(() => ToggleExpanded(index));

            AudioClip clip = FirstClip(entry);
            bool previewing = IsPreviewing(index);
            using (new EditorGUI.DisabledScope(clip == null && !previewing))
            {
                string tooltip = clip == null ? "No AudioClip to preview." : (previewing ? "Stop the preview" : "Preview with this entry's volume and pitch");
                if (GUI.Button(GameCoreEditorUI.Inset(c.Play, 2f, 2f), new GUIContent(previewing ? "■" : "▶", tooltip), GlyphButton))
                {
                    if (previewing) AudioPreviewPlayer.Stop();
                    else PlayPreview(index, clip, entry);
                }
            }

            if (string.IsNullOrEmpty(entry.Id) && !selected) GUI.Label(c.Id, "(no id)", GameCoreEditorUI.RowLabelMuted);
            GUI.SetNextControlName(IdControlName(index));
            EditorGUI.BeginChangeCheck();
            string newId = EditorGUI.DelayedTextField(GameCoreEditorUI.Inset(c.Id, 2f, 2f), entry.Id ?? "", selected ? EditorStyles.textField : IdLabelStyle);
            if (EditorGUI.EndChangeCheck() && newId != (entry.Id ?? ""))
            {
                Record("Rename Sound");
                entry.Id = newId.Trim();
                Dirty();
            }

            Rect tag = GameCoreEditorUI.Inset(c.Channel, 3f, 3f);
            if (e.type == EventType.Repaint) EditorGUI.DrawRect(tag, ChannelColor(entry.Channel));
            EditorGUI.BeginChangeCheck();
            int channel = EditorGUI.Popup(tag, Array.IndexOf(Channels, entry.Channel), ChannelNames, TagStyle);
            if (EditorGUI.EndChangeCheck() && channel >= 0)
            {
                Record("Change Sound Channel");
                entry.Channel = Channels[channel];
                Dirty();
            }

            if (c.ShowClip)
            {
                EditorGUI.BeginChangeCheck();
                var newClip = (AudioClip)EditorGUI.ObjectField(GameCoreEditorUI.Inset(c.Clip, 2f, 2f), entry.DirectClip, typeof(AudioClip), false);
                if (EditorGUI.EndChangeCheck())
                {
                    Record("Assign Sound Clip");
                    entry.DirectClip = newClip;
                    Dirty();
                }
            }

            var sliderRect = new Rect(c.Volume.x + 4f, c.Volume.y + (c.Volume.height - 16f) * 0.5f, c.Volume.width - 8f, 16f);
            EditorGUI.BeginChangeCheck();
            float volume = GUI.HorizontalSlider(sliderRect, entry.DefaultVolume, 0f, 1f);
            if (EditorGUI.EndChangeCheck())
            {
                Record("Change Sound Volume");
                entry.DefaultVolume = Mathf.Round(volume * 100f) / 100f;
                Dirty();
                if (previewing) AudioPreviewPlayer.SetVolume(entry.DefaultVolume);
            }

            string problem = index < _entryProblems.Length ? _entryProblems[index] : null;
            if (problem != null) GUI.Label(c.Problem, new GUIContent(WarnIcon, problem));

            if (GUI.Button(c.Delete, new GUIContent("✕", "Delete this entry"), GameCoreEditorUI.RowLabelMuted))
                Defer(() => DeleteEntries(new List<int> { index }));

            if (previewing && e.type == EventType.Repaint)
                EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 2f, rect.width * AudioPreviewPlayer.Progress01, 2f), GameCoreEditorUI.Accent);

            if (e.type == EventType.MouseDown && e.button == 0 && rect.Contains(e.mousePosition))
            {
                // Click on the row background: commit any text field that is being edited.
                GUIUtility.keyboardControl = 0;
                e.Use();
            }
        }

        private void ClickSelect(int index, int row, Event e)
        {
            if (e.control || e.command)
            {
                if (!_selected.Remove(index)) _selected.Add(index);
                _anchor = index;
            }
            else if (e.shift && _anchor >= 0 && _view.IndexOf(_anchor) >= 0)
            {
                int from = _view.IndexOf(_anchor);
                _selected.Clear();
                for (int i = Mathf.Min(from, row); i <= Mathf.Max(from, row); i++) _selected.Add(_view[i]);
            }
            else
            {
                if (_selected.Count == 1 && _selected.Contains(index)) return;
                SelectOnly(index);
            }
            GameCoreEditorUI.Repaint();
        }

        private void SelectOnly(int index)
        {
            _selected.Clear();
            _selected.Add(index);
            _anchor = index;
            GameCoreEditorUI.Repaint();
        }

        private void ToggleExpanded(int index)
        {
            if (!_expanded.Remove(index)) _expanded.Add(index);
        }

        // ================================================================ detail

        private void DrawDetail(int index, AudioClipEntry entry)
        {
            float previousLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 118f;
            EditorGUILayout.BeginVertical(DetailBox);

            bool twoColumns = _mainWidth >= 640f;
            if (twoColumns)
            {
                float columnWidth = (_mainWidth - GUI.skin.verticalScrollbar.fixedWidth - 60f) * 0.5f;
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.BeginVertical(GUILayout.Width(columnWidth));
                DrawPlaybackFields(index, entry);
                EditorGUILayout.EndVertical();
                GUILayout.Space(12f);
                EditorGUILayout.BeginVertical();
                DrawSpatialFields(entry);
                EditorGUILayout.EndVertical();
                EditorGUILayout.EndHorizontal();
            }
            else
            {
                DrawPlaybackFields(index, entry);
                GUILayout.Space(4f);
                DrawSpatialFields(entry);
            }

            GUILayout.Space(2f);
            Rect info = GUILayoutUtility.GetRect(10f, 16f, GUILayout.ExpandWidth(true));
            GUI.Label(info, ClipInfo(FirstClip(entry)), GameCoreEditorUI.RowLabelMuted);
            DrawDetailButtons(index, entry);

            EditorGUILayout.EndVertical();
            EditorGUIUtility.labelWidth = previousLabelWidth;
        }

        private void DrawPlaybackFields(int index, AudioClipEntry entry)
        {
            EditorGUI.BeginChangeCheck();
            var clip = (AudioClip)EditorGUILayout.ObjectField("Clip", entry.DirectClip, typeof(AudioClip), false);
            if (EditorGUI.EndChangeCheck())
            {
                Record("Assign Sound Clip");
                entry.DirectClip = clip;
                Dirty();
            }

            int variationCount = entry.Variations != null ? entry.Variations.Length : 0;
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(new GUIContent("Variations (" + variationCount + ")",
                "Optional. When set, one of them is picked on every play. How: Play mode in the Audio Editor."));
            if (GUILayout.Button(new GUIContent("＋", "Add a variation slot"), EditorStyles.miniButton, GUILayout.Width(24f)))
                Defer(() => EditVariations(entry, list => list.Add(null)));
            EditorGUILayout.EndHorizontal();

            for (int i = 0; i < variationCount; i++)
            {
                int slot = i;
                AudioClip variation = entry.Variations[i];
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(12f);
                using (new EditorGUI.DisabledScope(variation == null))
                {
                    if (GUILayout.Button(new GUIContent("▶", "Preview this variation"), EditorStyles.miniButton, GUILayout.Width(22f)))
                        PlayPreview(index, variation, entry);
                }
                EditorGUI.BeginChangeCheck();
                var changed = (AudioClip)EditorGUILayout.ObjectField(variation, typeof(AudioClip), false);
                if (EditorGUI.EndChangeCheck())
                {
                    Record("Assign Sound Variation");
                    entry.Variations[i] = changed;
                    Dirty();
                }
                using (new EditorGUI.DisabledScope(i == 0))
                {
                    if (GUILayout.Button(new GUIContent("▲", "Move up"), EditorStyles.miniButton, GUILayout.Width(22f)))
                        Defer(() => EditVariations(entry, list => Swap(list, slot, slot - 1)));
                }
                using (new EditorGUI.DisabledScope(i == variationCount - 1))
                {
                    if (GUILayout.Button(new GUIContent("▼", "Move down"), EditorStyles.miniButton, GUILayout.Width(22f)))
                        Defer(() => EditVariations(entry, list => Swap(list, slot, slot + 1)));
                }
                if (GUILayout.Button(new GUIContent("−", "Remove this variation slot"), EditorStyles.miniButton, GUILayout.Width(22f)))
                    Defer(() => EditVariations(entry, list => list.RemoveAt(slot)));
                EditorGUILayout.EndHorizontal();
            }

            EditorGUI.BeginChangeCheck();
            string key = EditorGUILayout.DelayedTextField(new GUIContent("Addressables key", "Loaded through the asset provider when no clip is assigned."),
                entry.AddressablesKey ?? "");
            if (EditorGUI.EndChangeCheck())
            {
                Record("Change Addressables Key");
                entry.AddressablesKey = key.Trim();
                Dirty();
            }

            if (SliderField("Default volume", ref entry.DefaultVolume, 0f, 1f) && IsPreviewing(index))
                AudioPreviewPlayer.SetVolume(entry.DefaultVolume);
            if (SliderField("Pitch", ref entry.Pitch, 0.1f, 3f) && IsPreviewing(index))
                AudioPreviewPlayer.SetPitch(entry.Pitch);
            SliderField("Pitch variance", ref entry.PitchVariance, 0f, 0.5f);

            EditorGUI.BeginChangeCheck();
            float cooldown = EditorGUILayout.FloatField(new GUIContent("Cooldown (s)", "Minimum time between two plays of this id. 0 = no limit."), entry.CooldownSeconds);
            if (EditorGUI.EndChangeCheck())
            {
                Record("Change Sound Cooldown");
                entry.CooldownSeconds = Mathf.Max(0f, cooldown);
                Dirty();
            }

            EditorGUI.BeginChangeCheck();
            int polyphony = EditorGUILayout.IntField(new GUIContent("Max polyphony", "How many voices of this id may play at once. 0 = no limit."), entry.MaxPolyphony);
            if (EditorGUI.EndChangeCheck())
            {
                Record("Change Sound Polyphony");
                entry.MaxPolyphony = Mathf.Max(0, polyphony);
                Dirty();
            }

            EditorGUI.BeginChangeCheck();
            bool loop = EditorGUILayout.Toggle("Loop", entry.Loop);
            if (EditorGUI.EndChangeCheck())
            {
                Record("Change Sound Loop");
                entry.Loop = loop;
                Dirty();
            }
        }

        private void DrawSpatialFields(AudioClipEntry entry)
        {
            EditorGUILayout.LabelField("3D", EditorStyles.boldLabel);
            SliderField("Spatial blend", ref entry.SpatialBlend, 0f, 1f);
            Rect scale = GUILayoutUtility.GetRect(10f, 12f, GUILayout.ExpandWidth(true));
            scale.xMin += EditorGUIUtility.labelWidth + 2f;
            scale.xMax -= 55f;
            if (scale.width > 60f)
            {
                GUI.Label(scale, "2D", TinyLeft);
                GUI.Label(scale, "Mix", TinyCenter);
                GUI.Label(scale, "3D", TinyRight);
            }

            using (new EditorGUI.DisabledScope(entry.SpatialBlend <= 0f))
            {
                EditorGUI.BeginChangeCheck();
                float min = EditorGUILayout.FloatField(new GUIContent("Min distance", "Full volume inside this radius. Only used when the blend is above 0."), entry.MinDistance);
                float max = EditorGUILayout.FloatField(new GUIContent("Max distance", "Inaudible (or no further attenuation) beyond this radius."), entry.MaxDistance);
                if (EditorGUI.EndChangeCheck())
                {
                    Record("Change Sound Distance");
                    entry.MinDistance = Mathf.Max(0.1f, min);
                    entry.MaxDistance = Mathf.Max(1f, max);
                    Dirty();
                }
            }

            EditorGUI.BeginChangeCheck();
            var rolloff = (AudioRolloffMode)EditorGUILayout.EnumPopup("Rolloff", entry.RolloffMode);
            if (EditorGUI.EndChangeCheck())
            {
                Record("Change Sound Rolloff");
                entry.RolloffMode = rolloff;
                Dirty();
            }
            SliderField("Doppler level", ref entry.DopplerLevel, 0f, 5f);
        }

        private bool SliderField(string label, ref float value, float min, float max)
        {
            EditorGUI.BeginChangeCheck();
            float changed = EditorGUILayout.Slider(label, value, min, max);
            if (!EditorGUI.EndChangeCheck()) return false;
            Record("Change " + label);
            value = changed;
            Dirty();
            return true;
        }

        private void EditVariations(AudioClipEntry entry, Action<List<AudioClip>> edit)
        {
            var list = new List<AudioClip>(entry.Variations ?? Array.Empty<AudioClip>());
            Record("Edit Sound Variations");
            edit(list);
            entry.Variations = list.ToArray();
            Dirty();
        }

        private static void Swap(List<AudioClip> list, int a, int b)
        {
            if (a < 0 || b < 0 || a >= list.Count || b >= list.Count) return;
            AudioClip temp = list[a];
            list[a] = list[b];
            list[b] = temp;
        }

        private void DrawDetailButtons(int index, AudioClipEntry entry)
        {
            AudioClip clip = FirstClip(entry);
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(clip == null))
            {
                if (GUILayout.Button(new GUIContent("▶ Play", clip == null ? "Assign an AudioClip first." : "Preview in the editor (no mixer, no cooldown)"), GUILayout.Width(70f)))
                    PlayPreview(index, clip, entry);
            }
            if (GUILayout.Button(new GUIContent("■ Stop", "Stop the editor preview"), GUILayout.Width(70f))) AudioPreviewPlayer.Stop();
            if (GUILayout.Button(new GUIContent("Edit clips…", "Waveform editor: trim, fades, pan, effects, automation, play mode"), GUILayout.Width(86f)))
                Defer(() => AudioEditorTab.Open(_library, index));
            if (_liveVisible)
            {
                bool canPlay = _liveAudio != null && !string.IsNullOrEmpty(entry.Id);
                using (new EditorGUI.DisabledScope(!canPlay))
                {
                    string tooltip = _liveAudio == null ? "The running game has no IAudioService."
                        : (string.IsNullOrEmpty(entry.Id) ? "Give the entry an id first."
                            : "Calls IAudioService.Play(\"" + entry.Id + "\") in the running game: mixer, cooldown and polyphony apply.");
                    if (GUILayout.Button(new GUIContent("▶ in game", tooltip), GUILayout.Width(86f))) PlayInGame(entry.Id);
                }
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            var sequence = new List<AudioClip>();
            if (entry.Variations != null)
            {
                for (int i = 0; i < entry.Variations.Length; i++)
                    if (entry.Variations[i] != null) sequence.Add(entry.Variations[i]);
            }
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(sequence.Count == 0))
            {
                string tooltip = sequence.Count == 0 ? "This entry has no variations." : "Preview the " + sequence.Count + " variation(s) one after another";
                if (GUILayout.Button(new GUIContent("Play all variations in sequence", tooltip), GUILayout.Width(210f)))
                {
                    _previewIndex = index;
                    _previewLibrary = _library;
                    AudioPreviewPlayer.RepaintCallback = GameCoreEditorUI.RepaintHost;
                    AudioPreviewPlayer.PlaySequence(sequence, entry.DefaultVolume, entry.Pitch, entry.GetClipEdit);
                }
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        private string ClipInfo(AudioClip clip)
        {
            if (clip == null) return "No AudioClip assigned.";
            if (_clipInfo.TryGetValue(clip, out string cached)) return cached;

            string info = clip.name + ":  " + clip.length.ToString("0.00") + " s,  " + clip.channels + " ch,  " + clip.frequency + " Hz,  " + clip.loadType;
            try
            {
                string path = AssetDatabase.GetAssetPath(clip);
                if (!string.IsNullOrEmpty(path))
                {
                    long compressed = 0;
                    if (AssetImporter.GetAtPath(path) is AudioImporter importer)
                    {
                        // AudioImporter.compSize is internal (the Inspector shows it as "Imported Size").
                        PropertyInfo property = typeof(AudioImporter).GetProperty("compSize", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        if (property != null) compressed = Convert.ToInt64(property.GetValue(importer, null));
                    }
                    if (compressed > 0) info += ",  " + GameCoreEditorUI.FormatSize(compressed) + " compressed";
                    else if (File.Exists(path)) info += ",  " + GameCoreEditorUI.FormatSize(new FileInfo(path).Length) + " on disk";
                }
            }
            catch (Exception) { /* size is optional */ }

            _clipInfo[clip] = info;
            return info;
        }

        // ================================================================ preview + entry operations

        private bool IsPreviewing(int index)
        {
            return _previewIndex == index && _previewLibrary == _library && AudioPreviewPlayer.IsPlayingAny;
        }

        private void PlayPreview(int index, AudioClip clip, AudioClipEntry entry)
        {
            if (clip == null) return;
            _previewIndex = index;
            _previewLibrary = _library;
            AudioPreviewPlayer.RepaintCallback = GameCoreEditorUI.RepaintHost;
            AudioClipEdit edit = entry.GetClipEdit(clip);
            if (edit != null) AudioPreviewPlayer.PlayEdited(clip, edit, entry.DefaultVolume, entry.Pitch, entry.Loop);
            else AudioPreviewPlayer.Play(clip, entry.DefaultVolume, entry.Pitch, entry.Loop);
        }

        private void PlayInGame(string id)
        {
            if (_liveAudio == null) return;
            try
            {
                _liveAudio.Play(id);
                bool otherLibrary = _sceneLibrary != null && _sceneLibrary != _library;
                SetStatus(otherLibrary
                        ? "Sent Play(\"" + id + "\"). Note: the scene uses '" + _sceneLibrary.name + "', not the library shown here."
                        : "Sent Play(\"" + id + "\") to the running audio service.",
                    otherLibrary ? MessageType.Warning : MessageType.None);
            }
            catch (Exception ex)
            {
                SetStatus("Play(\"" + id + "\") failed: " + ex.Message, MessageType.Error);
            }
        }

        private void AddClipsAndReport(IEnumerable<AudioClip> clips, string verb)
        {
            if (_library == null) return;
            AudioChannel? channel = _channelFilter >= 0 ? Channels[_channelFilter] : (AudioChannel?)null;
            int added = AddClips(_library, clips, channel, out int skipped);
            if (added == 0 && skipped == 0)
            {
                SetStatus("No AudioClips found. Select clips in the Project window, or pick a folder that contains audio files.", MessageType.Warning);
                return;
            }
            SetStatus(verb + " " + added + ", skipped " + skipped + (skipped > 0 ? " (already in this library)." : "."));
        }

        private void ImportFolder()
        {
            string absolute = EditorUtility.OpenFolderPanel("Import audio folder", Application.dataPath, "");
            if (string.IsNullOrEmpty(absolute)) return;
            string folder = AbsoluteToAssetPath(absolute);
            if (folder == null)
            {
                EditorUtility.DisplayDialog("Import folder", "Pick a folder inside this project's Assets folder.", "OK");
                return;
            }
            AddClipsAndReport(CollectClipsInFolder(folder), "Imported");
        }

        private void HandleDrop(Rect area)
        {
            Event e = Event.current;
            if (e.type != EventType.DragUpdated && e.type != EventType.DragPerform) return;
            if (!area.Contains(e.mousePosition)) return;

            Object[] dragged = DragAndDrop.objectReferences;
            bool acceptable = false;
            for (int i = 0; i < dragged.Length && !acceptable; i++)
            {
                if (dragged[i] == null) continue;
                acceptable = dragged[i] is AudioClip || AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(dragged[i]));
            }
            if (!acceptable) return;

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                List<AudioClip> clips = CollectClips(dragged);
                Defer(() => AddClipsAndReport(clips, "Dropped: added"));
            }
            e.Use();
        }

        private void AddNewSound()
        {
            if (_library == null) return;
            if (_library.Entries == null) _library.Entries = new List<AudioClipEntry>();
            var ids = new HashSet<string>(CollectIds(_library));
            string id = "new_sound";
            for (int n = 2; ids.Contains(id); n++) id = "new_sound_" + n;

            Record("Add Sound");
            var entry = new AudioClipEntry { Id = id };
            if (_channelFilter >= 0) entry.Channel = Channels[_channelFilter];
            _library.Entries.Add(entry);
            Dirty();

            int index = _library.Entries.Count - 1;
            _search = "";
            SessionState.SetString(Prefs + "Search", "");
            if (_sortColumn != 0) SetSort(0);
            SelectOnly(index);
            _expanded.Add(index);
            _listScroll.y = 1000000f;
            _focusControl = IdControlName(index);
            SetStatus("Added '" + id + "'. Type its id, then assign a clip.");
        }

        private void ShowRowMenu(int index)
        {
            var targets = new List<int>(_selected);
            targets.Sort();
            bool multi = targets.Count > 1;
            AudioClipEntry entry = _library.Entries[index];
            var menu = new GenericMenu();

            if (!multi)
            {
                AudioClip clip = FirstClip(entry);
                string id = entry.Id ?? "";
                menu.AddItem(new GUIContent("Edit clips…"), false, () => AudioEditorTab.Open(_library, index));
                menu.AddItem(new GUIContent("Duplicate"), false, () => DuplicateEntry(index));
                menu.AddItem(new GUIContent("Copy id"), false, () => EditorGUIUtility.systemCopyBuffer = id);
                menu.AddItem(new GUIContent("Copy Core.Audio.Play(\"id\") snippet"), false,
                    () => EditorGUIUtility.systemCopyBuffer = "Core.Audio.Play(\"" + id + "\");");
                if (clip != null) menu.AddItem(new GUIContent("Ping clip"), false, () => EditorGUIUtility.PingObject(clip));
                else menu.AddDisabledItem(new GUIContent("Ping clip"));
                menu.AddSeparator("");
            }

            for (int i = 0; i < Channels.Length; i++)
            {
                AudioChannel channel = Channels[i];
                menu.AddItem(new GUIContent("Move to channel/" + ChannelNames[i]), !multi && entry.Channel == channel, () => MoveToChannel(targets, channel));
            }
            if (multi) menu.AddItem(new GUIContent("Set volume…"), false, () =>
            {
                _volumePopupTargets = targets;
                GameCoreEditorUI.Repaint();
            });
            menu.AddSeparator("");
            menu.AddItem(new GUIContent(multi ? "Delete " + targets.Count + " sounds…" : "Delete…"), false, () => DeleteEntries(targets));
            menu.ShowAsContext();
        }

        private bool ValidIndex(int index) => _library != null && _library.Entries != null && index >= 0 && index < _library.Entries.Count && _library.Entries[index] != null;

        private void DuplicateEntry(int index)
        {
            if (!ValidIndex(index)) return;
            AudioClipEntry copy = CloneEntry(_library.Entries[index]);
            var ids = new HashSet<string>(CollectIds(_library));
            string baseId = string.IsNullOrEmpty(copy.Id) ? "new_sound" : copy.Id + "_copy";
            copy.Id = baseId;
            for (int n = 2; ids.Contains(copy.Id); n++) copy.Id = baseId + "_" + n;

            Record("Duplicate Sound");
            _library.Entries.Insert(index + 1, copy);
            Dirty();

            var shifted = new HashSet<int>();
            foreach (int i in _expanded) shifted.Add(i > index ? i + 1 : i);
            _expanded.Clear();
            _expanded.UnionWith(shifted);
            if (_previewIndex > index) _previewIndex++;
            SelectOnly(index + 1);
            SetStatus("Duplicated as '" + copy.Id + "'.");
        }

        private void MoveToChannel(List<int> targets, AudioChannel channel)
        {
            if (_library == null) return;
            Record("Move Sounds To Channel");
            int moved = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                if (!ValidIndex(targets[i])) continue;
                _library.Entries[targets[i]].Channel = channel;
                moved++;
            }
            Dirty();
            SetStatus("Moved " + moved + " sound" + (moved == 1 ? "" : "s") + " to " + channel + ".");
        }

        private void ApplyVolume(List<int> targets, float volume)
        {
            if (_library == null) return;
            Record("Set Sound Volume");
            int changed = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                if (!ValidIndex(targets[i])) continue;
                _library.Entries[targets[i]].DefaultVolume = Mathf.Clamp01(volume);
                changed++;
            }
            Dirty();
            SetStatus("Set the volume of " + changed + " sound" + (changed == 1 ? "" : "s") + " to " + volume.ToString("0.00") + ".");
        }

        private void DeleteEntries(List<int> targets)
        {
            if (_library == null) return;
            var valid = new List<int>();
            for (int i = 0; i < targets.Count; i++)
                if (targets[i] >= 0 && targets[i] < _library.Entries.Count && !valid.Contains(targets[i])) valid.Add(targets[i]);
            if (valid.Count == 0) return;

            AudioClipEntry first = _library.Entries[valid[0]];
            string firstId = first == null || string.IsNullOrEmpty(first.Id) ? "(no id)" : first.Id;
            string message = valid.Count == 1
                ? "Delete sound '" + firstId + "' from '" + _library.name + "'?\n\nIts id and settings are removed; code that plays this id will stay silent. The AudioClip asset is not deleted."
                : "Delete " + valid.Count + " sounds from '" + _library.name + "'?\n\nTheir ids and settings are removed; code that plays these ids will stay silent. The AudioClip assets are not deleted.";
            if (!EditorUtility.DisplayDialog("Delete sound", message, "Delete", "Cancel")) return;

            RemoveIndices(valid, "Delete Sound");
            SetStatus("Deleted " + valid.Count + " sound" + (valid.Count == 1 ? "" : "s") + ". Ctrl+Z brings " + (valid.Count == 1 ? "it" : "them") + " back.");
        }

        private void RemoveIndices(List<int> indices, string undoName)
        {
            AudioPreviewPlayer.Stop();
            indices.Sort();
            Record(undoName);
            for (int i = indices.Count - 1; i >= 0; i--) _library.Entries.RemoveAt(indices[i]);
            Dirty();

            var remapped = new HashSet<int>();
            foreach (int expanded in _expanded)
            {
                if (indices.Contains(expanded)) continue;
                int shift = 0;
                for (int i = 0; i < indices.Count; i++)
                    if (indices[i] < expanded) shift++;
                remapped.Add(expanded - shift);
            }
            _expanded.Clear();
            _expanded.UnionWith(remapped);
            _selected.Clear();
            _anchor = -1;
            _previewIndex = -1;
        }

        // ================================================================ live panel (Play Mode)

        private void RefreshLive()
        {
            _liveVisible = Application.isPlaying;
            _liveAudio = null;
            _liveService = null;
            _voices.Clear();
            if (!_liveVisible) return;
            try
            {
                var root = GameCoreContext.RootContainer;
                if (root == null || !root.TryResolve<IAudioService>(out IAudioService audio)) return;
                _liveAudio = audio;
                _liveService = audio as AudioService;
                if (_liveService != null) _liveService.GetActiveVoices(_voices);
            }
            catch (Exception)
            {
                _liveAudio = null;
                _liveService = null;
                _voices.Clear();
            }
        }

        private void DrawLivePanel()
        {
            string title = _liveAudio == null ? "Live (Play Mode): no audio service"
                : "Live (Play Mode): " + (_liveService != null ? _voices.Count + " playing" : "custom IAudioService");
            bool open = EditorGUILayout.Foldout(_liveFoldout, title, true);
            if (open != _liveFoldout)
            {
                _liveFoldout = open;
                EditorPrefs.SetBool(Prefs + "LiveFoldout", open);
            }
            if (_liveFoldout) DrawLiveBody();
            GameCoreEditorUI.HorizontalLine();
        }

        private void DrawLiveBody()
        {
            if (_liveAudio == null)
            {
                GUILayout.Label("The running game has no IAudioService. Enable Audio on GameCoreRoot (or install AudioModuleInstaller), " +
                                "and make sure the scene has booted.", GameCoreEditorUI.WrapMini);
                return;
            }

            int perRow = _mainWidth >= 600f ? 3 : 2;
            int cells = Channels.Length + 1;
            for (int start = 0; start < cells; start += perRow)
            {
                Rect line = GUILayoutUtility.GetRect(10f, 20f, GUILayout.ExpandWidth(true));
                float cellWidth = line.width / perRow;
                for (int i = 0; i < perRow && start + i < cells; i++)
                    DrawMixCell(new Rect(line.x + cellWidth * i, line.y, cellWidth, line.height), start + i);
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Pause all", EditorStyles.miniButton, GUILayout.Width(74f))) _liveAudio.PauseAll(true);
            if (GUILayout.Button("Resume all", EditorStyles.miniButton, GUILayout.Width(78f))) _liveAudio.PauseAll(false);
            Rect hint = GUILayoutUtility.GetRect(10f, 18f, GUILayout.ExpandWidth(true));
            GUI.Label(hint, "Volume and mute changes are saved by the audio service itself and stay for the next run.", GameCoreEditorUI.RowLabelMuted);
            EditorGUILayout.EndHorizontal();

            if (_liveService == null)
            {
                GUILayout.Label("The \"Playing now\" list needs GameCore.Audio.AudioService; the registered IAudioService is another implementation.",
                    GameCoreEditorUI.WrapMini);
                return;
            }
            if (_voices.Count == 0)
            {
                GUILayout.Label("Playing now: nothing.", GameCoreEditorUI.WrapMini);
                return;
            }

            Rect header = GameCoreEditorUI.HeaderRow();
            header.width -= GUI.skin.verticalScrollbar.fixedWidth;
            DrawVoiceCells(header, -1);
            float height = Mathf.Min(_voices.Count, 5) * GameCoreEditorUI.RowHeight + 2f;
            _voiceScroll = EditorGUILayout.BeginScrollView(_voiceScroll, GUILayout.Height(height));
            for (int i = 0; i < _voices.Count; i++)
                DrawVoiceCells(RowRect(i, false), i);
            EditorGUILayout.EndScrollView();
        }

        private void DrawMixCell(Rect cell, int slot)
        {
            bool master = slot == 0;
            AudioChannel channel = master ? AudioChannel.Music : Channels[slot - 1];
            float volume = master ? _liveAudio.GetMasterVolume() : _liveAudio.GetChannelVolume(channel);
            bool muted = master ? _liveAudio.IsMasterMuted() : _liveAudio.IsChannelMuted(channel);

            cell = GameCoreEditorUI.Inset(cell, 4f, 1f);
            Rect label = GameCoreEditorUI.TakeLeft(ref cell, 62f);
            Rect mute = GameCoreEditorUI.TakeRight(ref cell, 24f);
            GUI.Label(label, master ? "Master" : ChannelNames[slot - 1], master ? GameCoreEditorUI.HeaderLabel : GameCoreEditorUI.RowLabel);

            var sliderRect = new Rect(cell.x + 2f, cell.y + 1f, Mathf.Max(10f, cell.width - 6f), 16f);
            EditorGUI.BeginChangeCheck();
            float newVolume = GUI.HorizontalSlider(sliderRect, volume, 0f, 1f);
            if (EditorGUI.EndChangeCheck())
            {
                if (master) _liveAudio.SetMasterVolume(newVolume);
                else _liveAudio.SetChannelVolume(channel, newVolume);
            }

            bool newMuted = GUI.Toggle(mute, muted, new GUIContent("M", muted ? "Unmute" : "Mute"), EditorStyles.miniButton);
            if (newMuted == muted) return;
            if (master) _liveAudio.SetMasterMuted(newMuted);
            else _liveAudio.SetChannelMuted(channel, newMuted);
        }

        /// <summary>Draws one row of the "Playing now" table, or its column titles when <paramref name="voiceIndex"/> is -1.</summary>
        private void DrawVoiceCells(Rect rect, int voiceIndex)
        {
            bool wide = _mainWidth >= 560f;
            Rect idRect = GameCoreEditorUI.TakeLeft(ref rect, 40f);
            Rect ping = GameCoreEditorUI.TakeRight(ref rect, 42f);
            Rect stop = GameCoreEditorUI.TakeRight(ref rect, 44f);
            Rect volumeRect = GameCoreEditorUI.TakeRight(ref rect, 44f);
            Rect bar = GameCoreEditorUI.TakeRight(ref rect, wide ? 150f : 70f);
            Rect channelRect = GameCoreEditorUI.TakeRight(ref rect, 72f);

            if (voiceIndex < 0)
            {
                GUI.Label(idRect, "Voice", GameCoreEditorUI.HeaderLabel);
                GUI.Label(rect, "Clip id", GameCoreEditorUI.HeaderLabel);
                GUI.Label(channelRect, "Channel", GameCoreEditorUI.HeaderLabel);
                GUI.Label(bar, "Time / length", GameCoreEditorUI.HeaderLabel);
                GUI.Label(volumeRect, "Vol", GameCoreEditorUI.HeaderLabel);
                return;
            }

            AudioVoiceDebugInfo voice = _voices[voiceIndex];
            AudioSource source = voice.Source;
            AudioClip clip = source != null ? source.clip : null;
            string clipId = voice.ClipId ?? "";
            if (clip != null && clipId.StartsWith("__clip_", StringComparison.Ordinal)) clipId = clip.name + " (direct clip)";
            if (voice.IsMusic) clipId += "  [music]";

            GUI.Label(idRect, voice.VoiceId.ToString(), GameCoreEditorUI.RowLabelMuted);
            GUI.Label(rect, clipId, GameCoreEditorUI.RowLabel);
            GameCoreEditorUI.Pill(channelRect, voice.Channel.ToString().ToUpperInvariant(), ChannelColor(voice.Channel));
            if (source != null && clip != null && clip.length > 0f)
            {
                Rect barRect = bar;
                if (wide)
                {
                    Rect text = GameCoreEditorUI.TakeRight(ref barRect, 78f);
                    GUI.Label(text, source.time.ToString("0.0") + " / " + clip.length.ToString("0.0") + " s", GameCoreEditorUI.RowLabelRight);
                }
                GameCoreEditorUI.Bar(GameCoreEditorUI.Inset(barRect, 4f, 0f), source.time / clip.length, GameCoreEditorUI.Accent);
            }
            GUI.Label(volumeRect, source != null ? source.volume.ToString("0.00") : "", GameCoreEditorUI.RowLabelRight);
            if (GUI.Button(GameCoreEditorUI.Inset(stop, 2f, 2f), new GUIContent("Stop", "Stop this voice (StopVoice)"), EditorStyles.miniButton))
            {
                _liveService.StopVoice(voice.VoiceId);
                GameCoreEditorUI.Repaint();
            }
            using (new EditorGUI.DisabledScope(source == null))
            {
                if (GUI.Button(GameCoreEditorUI.Inset(ping, 2f, 2f), new GUIContent("Ping", "Show the AudioSource in the Hierarchy"), EditorStyles.miniButton))
                    EditorGUIUtility.PingObject(source);
            }
        }

        // ================================================================ status bar

        private void DrawStatusBar()
        {
            int total = _library != null && _library.Entries != null ? _library.Entries.Count : 0;
            string right = total + " entries, " + _view.Count + " shown, " + _problemEntryCount + " problem" + (_problemEntryCount == 1 ? "" : "s");
            bool recent = !string.IsNullOrEmpty(_status) && EditorApplication.timeSinceStartup - _statusTime < 12.0;
            if (recent) GameCoreEditorUI.StatusBar(_status, right, _statusType);
            else if (_problems.Count > 0) GameCoreEditorUI.StatusBar(_problems[0], right, MessageType.Warning);
            else GameCoreEditorUI.StatusBar(string.IsNullOrEmpty(_status) ? "Right-click a row for more actions." : _status, right);
        }

        // ================================================================ styles

        private static GUIStyle IdLabelStyle => _idLabelStyle ??= new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleLeft,
            clipping = TextClipping.Clip,
            wordWrap = false,
            padding = new RectOffset(3, 3, 0, 0)
        };

        private static GUIStyle TagStyle
        {
            get
            {
                if (_tagStyle != null) return _tagStyle;
                _tagStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontStyle = FontStyle.Bold,
                    clipping = TextClipping.Clip,
                    padding = new RectOffset(2, 2, 0, 0)
                };
                _tagStyle.normal.textColor = _tagStyle.hover.textColor = _tagStyle.active.textColor = _tagStyle.focused.textColor = Color.white;
                return _tagStyle;
            }
        }

        private static GUIStyle GlyphButton => _glyphButton ??= new GUIStyle(EditorStyles.miniButton)
        {
            padding = new RectOffset(0, 0, 0, 0),
            alignment = TextAnchor.MiddleCenter
        };

        private static GUIStyle DetailBox => _detailBox ??= new GUIStyle(EditorStyles.helpBox)
        {
            padding = new RectOffset(10, 10, 6, 8),
            margin = new RectOffset(18, 4, 0, 6)
        };

        private static GUIStyle TinyLeft => _tinyLeft ??= new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.UpperLeft, fontSize = 9, padding = new RectOffset(0, 0, 0, 0)
        };

        private static GUIStyle TinyCenter => _tinyCenter ??= new GUIStyle(TinyLeft) { alignment = TextAnchor.UpperCenter };

        private static GUIStyle TinyRight => _tinyRight ??= new GUIStyle(TinyLeft) { alignment = TextAnchor.UpperRight };

        private static Texture WarnIcon
        {
            get
            {
                if (_warnIcon == null) _warnIcon = EditorGUIUtility.IconContent("console.warnicon.sml").image;
                return _warnIcon;
            }
        }

        // ================================================================ bulk volume popup

        private sealed class VolumePopup : PopupWindowContent
        {
            private readonly AudioDashboardTab _tab;
            private readonly List<int> _targets;
            private float _volume = 1f;

            public VolumePopup(AudioDashboardTab tab, List<int> targets)
            {
                _tab = tab;
                _targets = targets;
            }

            public override Vector2 GetWindowSize() => new Vector2(260f, 70f);

            public override void OnGUI(Rect rect)
            {
                GUILayout.Label("Set default volume of " + _targets.Count + " sounds", EditorStyles.boldLabel);
                _volume = EditorGUILayout.Slider(_volume, 0f, 1f);
                EditorGUILayout.BeginHorizontal();
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Cancel", GUILayout.Width(70f))) editorWindow.Close();
                if (GUILayout.Button("Apply", GUILayout.Width(70f)))
                {
                    _tab.ApplyVolume(_targets, _volume);
                    editorWindow.Close();
                }
                EditorGUILayout.EndHorizontal();
            }
        }

        // ================================================================ menu

        [MenuItem("GameCore/Audio/Sound Manager (Hub)", false, 21)]
        private static void OpenInHub() => GameCoreDashboardWindow.Open("core.audio");

        [MenuItem("GameCore/Audio/Sound Manager (Window)", false, 22)]
        internal static void OpenInWindow() => GameCoreToolWindow.Open<AudioDashboardTab>("GameCore Audio", new Vector2(760f, 480f));

        [MenuItem("Assets/GameCore/Add To Audio Library", true)]
        private static bool AddToLibraryValidate() => Selection.GetFiltered<AudioClip>(SelectionMode.Assets).Length > 0;

        [MenuItem("Assets/GameCore/Add To Audio Library", false, 1100)]
        private static void AddToLibrary()
        {
            AudioLibrarySO library = LoadLastEditedLibrary();
            if (library == null)
            {
                EditorUtility.DisplayDialog("Add To Audio Library",
                    "No audio library has been edited in the Sound Manager yet. Open GameCore > Audio > Sound Manager and pick or create a library first.", "OK");
                return;
            }

            int added = AddClips(library, Selection.GetFiltered<AudioClip>(SelectionMode.Assets), null, out int skipped);
            Debug.Log("[GameCore Audio] Added " + added + ", skipped " + skipped + " (already referenced) in '" + library.name + "'.", library);
            EditorGUIUtility.PingObject(library);
        }
    }

    /// <summary>Result list of "Find unused AudioClips under a folder…".</summary>
    internal sealed class AudioUnusedClipsWindow : EditorWindow
    {
        [SerializeField] private List<string> _paths = new List<string>();
        [SerializeField] private string _folder = "";
        [SerializeField] private int _libraryCount;
        private Vector2 _scroll;

        public static void Open(string folder, List<string> paths, int libraryCount)
        {
            var window = CreateInstance<AudioUnusedClipsWindow>();
            window.titleContent = new GUIContent("Unused AudioClips");
            window._folder = folder;
            window._paths = paths ?? new List<string>();
            window._libraryCount = libraryCount;
            window.minSize = new Vector2(420f, 240f);
            window.ShowUtility();
        }

        private void OnGUI()
        {
            GUILayout.Label(_paths.Count + " AudioClip" + (_paths.Count == 1 ? "" : "s") + " under " + _folder + " not referenced by any of the " +
                            _libraryCount + " audio librar" + (_libraryCount == 1 ? "y" : "ies") + ".", GameCoreEditorUI.WrapMini);
            GameCoreEditorUI.HorizontalLine();

            if (_paths.Count == 0)
            {
                GameCoreEditorUI.EmptyStateFill("Every AudioClip in this folder is used by a library.");
                return;
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
            for (int i = 0; i < _paths.Count; i++)
            {
                Rect rect = GUILayoutUtility.GetRect(10f, GameCoreEditorUI.RowHeight, GUILayout.ExpandWidth(true));
                if ((i & 1) == 1 && Event.current.type == EventType.Repaint) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowZebra);
                Rect ping = GameCoreEditorUI.TakeRight(ref rect, 48f);
                GUI.Label(rect, new GUIContent(_paths[i], _paths[i]), GameCoreEditorUI.RowLabel);
                if (GUI.Button(GameCoreEditorUI.Inset(ping, 2f, 2f), "Ping", EditorStyles.miniButton))
                    EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<Object>(_paths[i]));
            }
            EditorGUILayout.EndScrollView();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Select all in Project", GUILayout.Width(150f)))
            {
                var objects = new List<Object>();
                for (int i = 0; i < _paths.Count; i++)
                {
                    Object asset = AssetDatabase.LoadAssetAtPath<Object>(_paths[i]);
                    if (asset != null) objects.Add(asset);
                }
                Selection.objects = objects.ToArray();
            }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Close", GUILayout.Width(70f))) Close();
            EditorGUILayout.EndHorizontal();
        }
    }
}
#endif
