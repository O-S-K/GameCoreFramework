using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Audio
{
    /// <summary>
    /// Scene-visible installer for GameCore.Audio (BGM cross-fade, anti-spam pooled SFX, 3D spatial, AudioMixer).
    /// </summary>
    public sealed class AudioInstallerBehaviour : MonoModuleInstaller
    {
        [Header("Audio Configuration")]
        [SerializeField] private AudioLibrarySO _audioLibrary;
        [SerializeField, Min(4)] private int _initialPoolSize = 16;

        public void Configure(AudioLibrarySO library, int poolSize = 16)
        {
            _audioLibrary = library;
            _initialPoolSize = Mathf.Max(4, poolSize);
        }

        public override void Install(ServiceContainer container)
        {
            container.Install(new AudioModuleInstaller(_audioLibrary, _initialPoolSize));
        }
    }
}
