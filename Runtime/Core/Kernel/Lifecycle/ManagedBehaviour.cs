using UnityEngine;

namespace GameCore.Kernel
{
    /// <summary>
    /// High-performance MonoBehaviour base class for the Managed Update Manager pattern.
    /// - Declares ZERO Unity Update()/FixedUpdate()/LateUpdate() magic methods (eliminating C++ <-> C# interop overhead).
    /// - Auto-registers on OnEnable() and auto-unregisters on OnDisable() / OnDestroy() — 100% Object Pool safe.
    /// - Subclasses simply implement ITickable, IUnscaledTickable, IFixedTickable, and/or ILateTickable.
    /// </summary>
    public abstract class ManagedBehaviour : MonoBehaviour, ITickGrouped, IPrioritized
    {
        [Header("Managed Update")]
        [SerializeField] private TickGroup _tickGroup = TickGroup.Gameplay;
        [SerializeField] private int _tickPriority = 0;

        private ITickService _registeredService;

        public virtual TickGroup TickGroup => _tickGroup;
        public virtual int Priority => _tickPriority;
        public bool IsRegisteredForTick => _registeredService != null;

        public void ConfigureTick(TickGroup group, int priority = 0)
        {
            bool wasRegistered = _registeredService != null;
            if (wasRegistered) UnregisterFromTick();
            _tickGroup = group;
            _tickPriority = priority;
            if (wasRegistered && isActiveAndEnabled) RegisterToTick();
        }

        protected virtual void OnEnable()
        {
            RegisterToTick();
            OnManagedEnable();
        }

        protected virtual void OnDisable()
        {
            OnManagedDisable();
            UnregisterFromTick();
        }

        protected virtual void OnDestroy()
        {
            UnregisterFromTick();
        }

        protected virtual void OnManagedEnable() { }
        protected virtual void OnManagedDisable() { }

        protected void RegisterToTick()
        {
            if (_registeredService != null) return;
            var svc = UpdateManagerHub.Active;
            svc.Register(this);
            _registeredService = svc;
        }

        protected void UnregisterFromTick()
        {
            if (_registeredService == null) return;
            _registeredService.Unregister(this);
            _registeredService = null;
        }
    }
}
