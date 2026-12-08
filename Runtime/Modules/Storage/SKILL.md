---
name: gamecore-storage
description: How to save/load data with GameCore.Storage using multi-format serializers (Json/Xml/Raw), multi-location backends (PersistentData/Cache/Custom/PlayerPrefs/WebGL), GZip compression, AES-256 encryption, backup recovery, migration, and AutoSaveService.
---

# GameCore.Storage Skill

## Setup
```csharp
container.Install(new StorageModuleInstaller(encryptionPassphrase: "your-secret-key"));
// Optional migrations:
container.RegisterCollectionItem<ISaveMigrator>(_ => new PlayerSaveMigrator());
```

## 3 Orthogonal Axes via `StorageOptions`
1. **Format (`StorageFormat`)**: `Json` (Newtonsoft + Unity Vector2/3/Quaternion/Color converters), `Xml`, `RawText`, `Binary` (raw `byte[]` or compact binary), or custom via `RegisterSerializer(...)`.
2. **Location (`StorageLocation`)**: `PersistentData`, `TemporaryCache`, `StreamingAssets` (auto-uses `UnityWebRequest` on Android/WebGL!), `DataPath`, `CustomPath`, `PlayerPrefs` (WebGL auto-routes `PersistentData` -> `PlayerPrefs`/IndexedDB, with key indexing for `ListKeys`/`DeleteAll`).
3. **Pipeline**: `Compress` (GZip), `Encrypt` (AES-256-CBC + HMAC-SHA256 tamper detection), `KeepBackup` (per-path locked atomic `.tmp` swap + `.bak` auto-recovery + `.corrupt` preservation), `SubFolder` (for Save Slots via `StorageOptions.Slot(1)`).

## Usage Patterns
```csharp
// Encrypted + Compressed Save Slot (Async — GZip & AES-HMAC offloaded to ThreadPool!)
var slot1 = StorageOptions.Slot(1);
var (found, data) = await Core.Storage.TryLoadAsync<ProfileData>("profile", slot1, ct);

// Fast Settings in PlayerPrefs
Core.Storage.Save("settings", settingsData, StorageOptions.Prefs());

// Binary raw bytes or XML Export to Custom Path
Core.Storage.Save("replay", rawBytes, StorageOptions.Custom(dir, StorageFormat.Binary));

// Debounced Auto-Save (multi-slot safe; auto-flushes synchronously on App Pause & Quit!)
Core.AutoSave.MarkDirty("profile", () => _profile, slot1, debounceSeconds: 1.5f);

// Cloud Save Export / Import & Slot Wipe
byte[] blob = Core.Storage.ExportRawBytes("profile", slot1);
Core.Storage.ImportRawBytes("profile", blob, StorageOptions.Slot(2));
Core.Storage.DeleteAll(slot1);
```

## Pitfalls to Avoid
- Do NOT call `SaveAsync` every time a player picks up 1 coin in a loop; use `IAutoSaveService.MarkDirty(...)`.
- Always implement `IVersionedData` on long-lived save models so `ISaveMigrator` can upgrade old player saves safely.
