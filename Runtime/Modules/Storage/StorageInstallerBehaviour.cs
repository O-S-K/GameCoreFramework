using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Storage
{
    /// <summary>
    /// Scene-visible installer for GameCore.Storage (multi-format, multi-location, GZip, AES-256, Backup, AutoSave).
    /// </summary>
    public sealed class StorageInstallerBehaviour : MonoModuleInstaller
    {
        [Header("Default Save Options")]
        [SerializeField] private StorageFormat _defaultFormat = StorageFormat.Json;
        [SerializeField] private StorageLocation _defaultLocation = StorageLocation.PersistentData;
        [SerializeField] private string _defaultSubFolder = "Saves";
        [SerializeField] private bool _encryptByDefault = false;
        [SerializeField] private bool _compressByDefault = true;
        [SerializeField] private bool _keepBackup = true;

        [Header("Security")]
        [SerializeField] private string _encryptionPassphrase = "";

        public void Configure(string passphrase, StorageOptions? defaultOptions = null)
        {
            _encryptionPassphrase = passphrase ?? "";
            if (defaultOptions.HasValue)
            {
                var o = defaultOptions.Value;
                _defaultFormat = o.Format;
                _defaultLocation = o.Location;
                _defaultSubFolder = o.SubFolder;
                _encryptByDefault = o.Encrypt;
                _compressByDefault = o.Compress;
                _keepBackup = o.KeepBackup;
            }
        }

        public override void Install(ServiceContainer container)
        {
            var opt = new StorageOptions
            {
                Format = _defaultFormat,
                Location = _defaultLocation,
                SubFolder = _defaultSubFolder,
                Encrypt = _encryptByDefault,
                Compress = _compressByDefault,
                KeepBackup = _keepBackup
            };
            container.Install(new StorageModuleInstaller(_encryptionPassphrase, opt));
        }
    }
}
