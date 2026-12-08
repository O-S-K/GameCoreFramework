using UnityEngine;

namespace GameCore.Kernel
{
    /// <summary>
    /// Scene-visible MonoBehaviour installer so Unity developers can inspect and configure every framework
    /// and gameplay module directly in the Hierarchy & Inspector while keeping core services pure C#.
    /// </summary>
    public abstract class MonoModuleInstaller : MonoBehaviour, IModuleInstaller
    {
        [SerializeField] private bool _enabledModule = true;
        public bool IsModuleEnabled => _enabledModule && gameObject.activeInHierarchy;

        public abstract void Install(ServiceContainer container);
    }
}
