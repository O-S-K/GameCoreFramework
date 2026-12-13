#if UNITY_EDITOR
using System;
using System.IO;
using GameCore.Editor.Dashboard;
using GameCore.Editor.Dashboard.Tabs;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Storage
{
    /// <summary>Menu shortcuts under GameCore/Storage: open the save data browser, open the storage folders, wipe local data.</summary>
    public static class StorageEditorMenu
    {
        private const string Root = "GameCore/Storage/";

        [MenuItem(Root + "Save Data Browser (Hub)", false, 20)]
        private static void OpenInHub() => GameCoreDashboardWindow.Open("core.storage");

        [MenuItem(Root + "Save Data Browser (Window)", false, 21)]
        private static void OpenInWindow() => GameCoreToolWindow.Open<StorageDashboardTab>("GameCore Storage", new Vector2(760f, 480f));

        [MenuItem(Root + "Open Persistent Data Folder", false, 40)]
        private static void OpenPersistent() => OpenFolder(Application.persistentDataPath);

        [MenuItem(Root + "Open Default Saves Folder", false, 41)]
        private static void OpenSaves() => OpenFolder(Path.Combine(Application.persistentDataPath, "Saves"));

        [MenuItem(Root + "Open Temporary Cache Folder", false, 42)]
        private static void OpenCache() => OpenFolder(Application.temporaryCachePath);

        [MenuItem(Root + "Open StreamingAssets Folder", false, 43)]
        private static void OpenStreaming() => OpenFolder(Application.streamingAssetsPath);

        [MenuItem(Root + "Clear Persistent Data Folder…", false, 60)]
        private static void ClearPersistentMenu()
        {
            string folder = Application.persistentDataPath;
            if (!Directory.Exists(folder))
            {
                EditorUtility.DisplayDialog("Clear Persistent Data Folder", "The folder does not exist, there is nothing to delete:\n" + folder, "OK");
                return;
            }

            if (!EditorUtility.DisplayDialog("Clear Persistent Data Folder",
                    "Delete every file and sub-folder in:\n" + folder +
                    "\n\nThis removes all local saves, backups and any other data the game or its SDKs stored there. It cannot be undone." +
                    (Application.isPlaying ? "\n\nThe game is running and may write its saves again." : ""),
                    "Delete everything", "Cancel"))
                return;

            int failed = ClearFolderContents(folder, out int deleted);
            if (failed > 0)
                Debug.LogWarning("[GameCore Storage] Deleted " + deleted + " item(s) from " + folder + "; " + failed + " could not be deleted (in use or read-only).");
            else
                Debug.Log("[GameCore Storage] Deleted " + deleted + " item(s) from " + folder + ".");
        }

        [MenuItem(Root + "Clear PlayerPrefs…", false, 61)]
        private static void ClearPlayerPrefsMenu()
        {
            if (!ConfirmClearPlayerPrefs()) return;
            PlayerPrefs.DeleteAll();
            PlayerPrefs.Save();
            Debug.Log("[GameCore Storage] All PlayerPrefs of this project were deleted.");
        }

        /// <summary>Asks before wiping PlayerPrefs. True when the user confirmed.</summary>
        public static bool ConfirmClearPlayerPrefs()
        {
            return EditorUtility.DisplayDialog("Delete ALL PlayerPrefs",
                "Delete every PlayerPrefs value of this project (" + Application.companyName + " / " + Application.productName + ")?\n\n" +
                "This is not limited to GameCore saves: audio settings, SDK consent flags, tutorial flags and anything else " +
                "stored with PlayerPrefs is wiped. It cannot be undone.",
                "Delete all", "Cancel");
        }

        /// <summary>
        /// Opens <paramref name="folder"/> in the file browser. When it does not exist the nearest existing parent is opened
        /// instead; nothing is created. Returns the folder that was opened, or null when no part of the path exists.
        /// </summary>
        public static string OpenFolder(string folder)
        {
            string existing = SaveBrowserLogic.NearestExistingFolder(folder);
            if (existing == null) return null;
            EditorUtility.OpenWithDefaultApp(existing);
            return existing;
        }

        /// <summary>
        /// Deletes the files and sub-folders inside <paramref name="folder"/> (the folder itself is kept).
        /// Returns how many top-level items could not be deleted; <paramref name="deleted"/> counts the ones that were.
        /// </summary>
        public static int ClearFolderContents(string folder, out int deleted)
        {
            deleted = 0;
            int failed = 0;
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return 0;

            foreach (string file in Directory.GetFiles(folder))
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                    deleted++;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    failed++;
                }
            }

            foreach (string dir in Directory.GetDirectories(folder))
            {
                try
                {
                    Directory.Delete(dir, true);
                    deleted++;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    failed++;
                }
            }
            return failed;
        }
    }
}
#endif
