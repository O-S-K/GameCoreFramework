#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using GameCore.Abstractions;
using GameCore.Audio;
using GameCore.Kernel;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// Audio library browser: lists every clip id of an AudioLibrarySO, previews clips without entering Play Mode,
    /// reports ids the game cannot play, and exposes the live mixer (volume / mute per channel) while playing.
    /// </summary>
    public sealed class AudioDashboardTab : IGameCoreDashboardTab
    {
        private static readonly AudioChannel[] Channels = (AudioChannel[])Enum.GetValues(typeof(AudioChannel));

        private readonly List<AudioLibrarySO> _libraries = new List<AudioLibrarySO>();
        private readonly List<string> _problems = new List<string>();
        private AudioLibrarySO _library;
        private string _search = "";
        private int _channelFilter = -1;
        private Vector2 _scroll;
        private AudioSource _previewSource;
        private string _previewId;

        public string Id => "core.audio";
        public string Title => "Audio";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 30;
        public string BadgeText => _problems.Count > 0 ? "WARN " + _problems.Count : "";

        public void OnEnable()
        {
            RefreshLibraries();
        }

        public void OnDisable()
        {
            StopPreview();
            if (_previewSource != null)
                UnityEngine.Object.DestroyImmediate(_previewSource.gameObject);
            _previewSource = null;
        }

        public void OnInspectorUpdate() { }

        public void OnGUI()
        {
            DrawLiveMixerCard();
            DrawLibraryCard();
        }

        // ---------------------------------------------------------------- live mixer

        private void DrawLiveMixerCard()
        {
            GameCoreDashboardStyles.BeginCard("Live mixer", "Volumes and mutes of the running IAudioService.");
            if (!Application.isPlaying || GameCoreContext.RootContainer == null ||
                !GameCoreContext.RootContainer.TryResolve<IAudioService>(out var audio))
            {
                EditorGUILayout.LabelField("Enter Play Mode with the Audio module installed to control the mixer.", GameCoreDashboardStyles.MutedLabel);
                GameCoreDashboardStyles.EndCard();
                return;
            }

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Master", EditorStyles.boldLabel, GUILayout.Width(80f));
            float master = EditorGUILayout.Slider(audio.GetMasterVolume(), 0f, 1f);
            if (!Mathf.Approximately(master, audio.GetMasterVolume())) audio.SetMasterVolume(master);
            bool masterMuted = GUILayout.Toggle(audio.IsMasterMuted(), "Mute", EditorStyles.miniButton, GUILayout.Width(50f));
            if (masterMuted != audio.IsMasterMuted()) audio.SetMasterMuted(masterMuted);
            EditorGUILayout.EndHorizontal();

            for (int i = 0; i < Channels.Length; i++)
            {
                AudioChannel channel = Channels[i];
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(channel.ToString(), GUILayout.Width(80f));
                float volume = EditorGUILayout.Slider(audio.GetChannelVolume(channel), 0f, 1f);
                if (!Mathf.Approximately(volume, audio.GetChannelVolume(channel))) audio.SetChannelVolume(channel, volume);
                bool muted = GUILayout.Toggle(audio.IsChannelMuted(channel), "Mute", EditorStyles.miniButton, GUILayout.Width(50f));
                if (muted != audio.IsChannelMuted(channel)) audio.SetChannelMuted(channel, muted);
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Pause all")) audio.PauseAll(true);
            if (GUILayout.Button("Resume all")) audio.PauseAll(false);
            EditorGUILayout.EndHorizontal();
            GameCoreDashboardStyles.EndCard();
        }

        // ---------------------------------------------------------------- library

        private void DrawLibraryCard()
        {
            GameCoreDashboardStyles.BeginCard("Audio library", "Clip ids are what you pass to Core.Audio.Play(\"id\").");

            EditorGUILayout.BeginHorizontal();
            var picked = (AudioLibrarySO)EditorGUILayout.ObjectField(_library, typeof(AudioLibrarySO), false);
            if (picked != _library)
            {
                _library = picked;
                Validate();
            }
            if (GUILayout.Button("Find", GUILayout.Width(50f)))
                RefreshLibraries();
            if (GUILayout.Button("New…", GUILayout.Width(50f)))
                CreateLibrary();
            EditorGUILayout.EndHorizontal();

            if (_library == null)
            {
                EditorGUILayout.HelpBox(
                    _libraries.Count == 0
                        ? "No AudioLibrarySO in this project yet. Create one, then assign it to GameCoreRoot > Audio Library."
                        : "Pick an AudioLibrarySO.",
                    MessageType.Info);
                GameCoreDashboardStyles.EndCard();
                return;
            }

            for (int i = 0; i < _problems.Count; i++)
                EditorGUILayout.HelpBox(_problems[i], MessageType.Warning);

            EditorGUILayout.BeginHorizontal();
            _search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField);
            string[] filterNames = BuildFilterNames();
            _channelFilter = EditorGUILayout.Popup(_channelFilter + 1, filterNames, GUILayout.Width(100f)) - 1;
            if (GUILayout.Button("Add selected clips", GUILayout.Width(130f)))
                AddSelectedClips();
            if (GUILayout.Button("Stop", GUILayout.Width(50f)))
                StopPreview();
            EditorGUILayout.EndHorizontal();

            List<AudioClipEntry> entries = _library.Entries;
            int shown = 0;
            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.MinHeight(160f), GUILayout.MaxHeight(420f));
            for (int i = 0; i < entries.Count; i++)
            {
                AudioClipEntry entry = entries[i];
                if (entry == null || !Matches(entry)) continue;
                DrawEntryRow(entry);
                shown++;
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.LabelField(shown + " of " + entries.Count + " entries", GameCoreDashboardStyles.MutedLabel);

            if (GUILayout.Button("Edit all fields in the Inspector"))
                Selection.activeObject = _library;

            GameCoreDashboardStyles.EndCard();
        }

        private void DrawEntryRow(AudioClipEntry entry)
        {
            AudioClip clip = FirstClip(entry);
            EditorGUILayout.BeginHorizontal();

            bool isPreviewing = _previewId == entry.Id && _previewSource != null && _previewSource.isPlaying;
            using (new EditorGUI.DisabledScope(clip == null))
            {
                if (GUILayout.Button(isPreviewing ? "■" : "▶", GUILayout.Width(26f)))
                {
                    if (isPreviewing) StopPreview();
                    else Preview(entry, clip);
                }
            }

            EditorGUILayout.SelectableLabel(string.IsNullOrEmpty(entry.Id) ? "(no id)" : entry.Id, GUILayout.Height(18f), GUILayout.MinWidth(140f));
            EditorGUILayout.LabelField(entry.Channel.ToString(), GameCoreDashboardStyles.MutedLabel, GUILayout.Width(64f));

            EditorGUI.BeginChangeCheck();
            float volume = EditorGUILayout.Slider(entry.DefaultVolume, 0f, 1f, GUILayout.Width(150f));
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_library, "Change audio volume");
                entry.DefaultVolume = volume;
                EditorUtility.SetDirty(_library);
                if (isPreviewing) _previewSource.volume = volume;
            }

            string source = clip != null
                ? clip.name + (entry.Variations != null && entry.Variations.Length > 0 ? " (+" + entry.Variations.Length + " var.)" : "")
                : (!string.IsNullOrEmpty(entry.AddressablesKey) ? "Addressables: " + entry.AddressablesKey : "— no clip —");
            EditorGUILayout.LabelField(source, GameCoreDashboardStyles.MutedLabel, GUILayout.MinWidth(120f));
            if (clip != null && GUILayout.Button("Ping", EditorStyles.miniButton, GUILayout.Width(40f)))
                EditorGUIUtility.PingObject(clip);

            EditorGUILayout.EndHorizontal();
        }

        private bool Matches(AudioClipEntry entry)
        {
            if (_channelFilter >= 0 && (int)entry.Channel != (int)Channels[_channelFilter]) return false;
            if (string.IsNullOrEmpty(_search)) return true;
            return (entry.Id ?? "").IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string[] BuildFilterNames()
        {
            var names = new string[Channels.Length + 1];
            names[0] = "All channels";
            for (int i = 0; i < Channels.Length; i++) names[i + 1] = Channels[i].ToString();
            return names;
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

        // ---------------------------------------------------------------- operations

        private void RefreshLibraries()
        {
            _libraries.Clear();
            foreach (string guid in AssetDatabase.FindAssets("t:AudioLibrarySO"))
            {
                var lib = AssetDatabase.LoadAssetAtPath<AudioLibrarySO>(AssetDatabase.GUIDToAssetPath(guid));
                if (lib != null) _libraries.Add(lib);
            }
            if (_library == null && _libraries.Count > 0)
                _library = _libraries[0];
            Validate();
        }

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

        private void Validate()
        {
            _problems.Clear();
            _problems.AddRange(FindProblems(_library));
        }

        private void CreateLibrary()
        {
            string path = EditorUtility.SaveFilePanelInProject("Create Audio Library", "AudioLibrarySO", "asset", "Where should the audio library be saved?");
            if (string.IsNullOrEmpty(path)) return;
            var asset = ScriptableObject.CreateInstance<AudioLibrarySO>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            _library = asset;
            RefreshLibraries();
            EditorGUIUtility.PingObject(asset);
        }

        private void AddSelectedClips()
        {
            var existing = new HashSet<string>();
            for (int i = 0; i < _library.Entries.Count; i++)
                if (_library.Entries[i] != null && !string.IsNullOrEmpty(_library.Entries[i].Id))
                    existing.Add(_library.Entries[i].Id);

            int added = 0;
            Undo.RecordObject(_library, "Add audio clips");
            foreach (UnityEngine.Object obj in Selection.GetFiltered(typeof(AudioClip), SelectionMode.Assets))
            {
                var clip = (AudioClip)obj;
                if (existing.Contains(clip.name)) continue;
                _library.Entries.Add(new AudioClipEntry
                {
                    Id = clip.name,
                    DirectClip = clip,
                    Channel = clip.length > 20f ? AudioChannel.Music : AudioChannel.Sfx,
                    Loop = clip.length > 20f
                });
                existing.Add(clip.name);
                added++;
            }

            if (added > 0)
            {
                EditorUtility.SetDirty(_library);
                AssetDatabase.SaveAssets();
                Validate();
            }
            else
            {
                EditorUtility.DisplayDialog("Add selected clips",
                    "Select one or more AudioClips in the Project window first. Clips whose name is already an id are skipped.", "OK");
            }
        }

        private void Preview(AudioClipEntry entry, AudioClip clip)
        {
            if (_previewSource == null)
            {
                GameObject go = EditorUtility.CreateGameObjectWithHideFlags("GameCore Audio Preview", HideFlags.HideAndDontSave, typeof(AudioSource));
                _previewSource = go.GetComponent<AudioSource>();
                _previewSource.playOnAwake = false;
            }

            _previewSource.Stop();
            _previewSource.clip = clip;
            _previewSource.volume = entry.DefaultVolume;
            _previewSource.pitch = entry.Pitch;
            _previewSource.loop = false;
            _previewSource.spatialBlend = 0f;
            _previewSource.Play();
            _previewId = entry.Id;
        }

        private void StopPreview()
        {
            if (_previewSource != null) _previewSource.Stop();
            _previewId = null;
        }

        [MenuItem("GameCore/Audio/Audio Library Browser", false, 21)]
        private static void OpenTab() => GameCoreDashboardWindow.Open("core.audio");
    }
}
#endif
