using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace GameCore.Kernel
{
    public interface IServiceScope : IDisposable
    {
        T Resolve<T>() where T : class;
        bool TryResolve<T>(out T service) where T : class;
        IReadOnlyList<T> ResolveAll<T>() where T : class;
        T Create<T>() where T : class;
        ServiceContainer CreateChildScope();
    }

    public interface IModuleInstaller
    {
        void Install(ServiceContainer container);
    }

    /// <summary>
    /// Lightweight hierarchical DI container with multi-binding (ResolveAll),
    /// startup validation, deterministic priority initialization, and LIFO disposal.
    /// Factory registrations (RegisterSingleton / RegisterTransient / RegisterInstance) use no reflection at all.
    /// Auto-wired registrations (Register&lt;T&gt;, Create&lt;T&gt;) reflect over the constructor once per type and cache the result;
    /// on IL2CPP with Managed Stripping Medium/High, mark those constructors with [UnityEngine.Scripting.Preserve] (see Docs~/IL2CPP.md).
    /// </summary>
    public sealed class ServiceContainer : IServiceScope
    {
        private enum Lifetime : byte
        {
            Singleton,
            Transient
        }

        private sealed class Registration
        {
            public Type ContractType;
            public Lifetime Lifetime;
            public Func<IServiceScope, object> Factory;
            public object Instance;
            public bool OwnsLifetime;
            public int Order;
        }

        private readonly ServiceContainer _parent;
        private readonly TickRunner _tickRunner;
        private readonly Dictionary<Type, List<Registration>> _registrations = new(32);
        private readonly List<Registration> _orderedRegistrations = new(32);
        private readonly List<IDisposable> _ownedDisposables = new(32);
        private readonly List<object> _registeredTickables = new(16);
        private readonly List<ServiceContainer> _children = new(4);
        private readonly HashSet<Type> _resolvingStack = new();

        private bool _isInitialized;
        private bool _isDisposed;
        private int _nextOrder;

        public IReadOnlyList<ServiceContainer> Children => _children;

        /// <summary>
        /// Increments whenever a registration is added/replaced or the container is disposed.
        /// Lets callers (e.g. the Core facade) cache resolved singletons and invalidate them safely.
        /// </summary>
        public int Version { get; private set; }

        public ServiceContainer(TickRunner tickRunner = null, ServiceContainer parent = null)
        {
            _parent = parent;
            _tickRunner = tickRunner ?? parent?._tickRunner;
        }

        public ServiceContainer Install(IModuleInstaller installer)
        {
            ThrowIfDisposed();
            if (installer == null) throw new ArgumentNullException(nameof(installer));
            installer.Install(this);
            return this;
        }

        public ServiceContainer RegisterInstance<TContract>(TContract instance, bool ownsLifetime = false, bool replaceExisting = true)
            where TContract : class
        {
            ThrowIfDisposed();
            if (instance == null) throw new ArgumentNullException(nameof(instance));

            var reg = new Registration
            {
                ContractType = typeof(TContract),
                Lifetime = Lifetime.Singleton,
                Instance = instance,
                OwnsLifetime = ownsLifetime,
                Order = _nextOrder++
            };

            AddRegistration(reg, replaceExisting);
            if (ownsLifetime && instance is IDisposable d && !_ownedDisposables.Contains(d))
                _ownedDisposables.Add(d);

            return this;
        }

        public ServiceContainer RegisterSingleton<TContract>(Func<IServiceScope, TContract> factory, bool replaceExisting = true)
            where TContract : class
        {
            ThrowIfDisposed();
            if (factory == null) throw new ArgumentNullException(nameof(factory));

            AddRegistration(new Registration
            {
                ContractType = typeof(TContract),
                Lifetime = Lifetime.Singleton,
                Factory = s => factory(s),
                OwnsLifetime = true,
                Order = _nextOrder++
            }, replaceExisting);

            return this;
        }

        public ServiceContainer RegisterSingleton<TContract, TImpl>(bool replaceExisting = true)
            where TContract : class
            where TImpl : class, TContract, new()
        {
            return RegisterSingleton<TContract>(_ => new TImpl(), replaceExisting);
        }

        /// <summary>
        /// One-line auto-wired singleton registration: automatically resolves all constructor parameters from the container!
        /// Eliminates verbose multi-line factory lambdas.
        /// </summary>
        public ServiceContainer Register<TContract, TImpl>(bool replaceExisting = true)
            where TContract : class
            where TImpl : class, TContract
        {
            var factory = BuildAutoWireFactory(typeof(TImpl));
            return RegisterSingleton<TContract>(scope => (TContract)factory(scope), replaceExisting);
        }

        /// <summary>
        /// One-line auto-wired concrete singleton registration: container.Register&lt;MyCombatSystem&gt;().
        /// </summary>
        public ServiceContainer Register<TConcrete>(bool replaceExisting = true)
            where TConcrete : class
        {
            return Register<TConcrete, TConcrete>(replaceExisting);
        }

        /// <summary>
        /// Appends an additional implementation for multi-binding (retrieved via ResolveAll&lt;T&gt;).
        /// </summary>
        public ServiceContainer RegisterCollectionItem<TContract>(Func<IServiceScope, TContract> factory)
            where TContract : class
        {
            return RegisterSingleton(factory, replaceExisting: false);
        }

        public ServiceContainer RegisterTransient<TContract>(Func<IServiceScope, TContract> factory, bool replaceExisting = true)
            where TContract : class
        {
            ThrowIfDisposed();
            if (factory == null) throw new ArgumentNullException(nameof(factory));

            AddRegistration(new Registration
            {
                ContractType = typeof(TContract),
                Lifetime = Lifetime.Transient,
                Factory = s => factory(s),
                OwnsLifetime = false,
                Order = _nextOrder++
            }, replaceExisting);

            return this;
        }

        public T Resolve<T>() where T : class
        {
            if (TryResolve<T>(out var service))
                return service;

            throw new InvalidOperationException(
                $"[ServiceContainer] Service '{typeof(T).FullName}' is not registered in this scope or any parent scope.");
        }

        public bool TryResolve<T>(out T service) where T : class
        {
            ThrowIfDisposed();
            if (TryResolveInternal(typeof(T), out var raw))
            {
                service = (T)raw;
                return true;
            }

            service = null;
            return false;
        }

        public IReadOnlyList<T> ResolveAll<T>() where T : class
        {
            ThrowIfDisposed();
            var result = new List<T>();
            CollectAllInternal(typeof(T), result);
            return result;
        }

        /// <summary>
        /// Validates that every registered singleton/transient in this scope can resolve without missing dependencies or cycles.
        /// Ideal for startup checks and EditMode architecture tests.
        /// </summary>
        public void Validate()
        {
            ThrowIfDisposed();
            for (int i = 0; i < _orderedRegistrations.Count; i++)
            {
                var reg = _orderedRegistrations[i];
                if (reg.Lifetime == Lifetime.Singleton)
                    GetOrCreateSingleton(reg);
                else
                    reg.Factory(this);
            }
        }

        /// <summary>
        /// Returns registered contract types for diagnostics/Editor inspection.
        /// </summary>
        public IReadOnlyList<Type> GetRegisteredContracts()
        {
            var list = new List<Type>(_registrations.Count);
            foreach (var key in _registrations.Keys)
                list.Add(key);
            return list;
        }

        public async UniTask InitializeAsync(CancellationToken ct = default)
        {
            ThrowIfDisposed();
            if (_isInitialized) return;

            var materialized = new List<(object Instance, int Priority, int Order)>(_orderedRegistrations.Count);
            var seen = new HashSet<object>();

            for (int i = 0; i < _orderedRegistrations.Count; i++)
            {
                var reg = _orderedRegistrations[i];
                if (reg.Lifetime != Lifetime.Singleton) continue;

                var instance = GetOrCreateSingleton(reg);
                if (instance != null && seen.Add(instance))
                {
                    int priority = instance is IPrioritized p ? p.Priority : 0;
                    materialized.Add((instance, priority, reg.Order));
                }
            }

            materialized.Sort((a, b) =>
            {
                int cmp = a.Priority.CompareTo(b.Priority);
                return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
            });

            for (int i = 0; i < materialized.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var inst = materialized[i].Instance;

                if (inst is IInitializable syncInit)
                    syncInit.Initialize();

                if (inst is IAsyncInitializable asyncInit)
                    await asyncInit.InitializeAsync(ct);

                if (_tickRunner != null && (inst is ITickable || inst is IUnscaledTickable || inst is IFixedTickable || inst is ILateTickable))
                {
                    _tickRunner.Register(inst);
                    _registeredTickables.Add(inst);
                }
            }

            _isInitialized = true;
        }

        public ServiceContainer CreateChildScope()
        {
            ThrowIfDisposed();
            var child = new ServiceContainer(_tickRunner, this);
            _children.Add(child);
            return child;
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            Version++;

            for (int i = _children.Count - 1; i >= 0; i--)
                _children[i].Dispose();
            _children.Clear();

            if (_tickRunner != null)
            {
                for (int i = 0; i < _registeredTickables.Count; i++)
                    _tickRunner.Unregister(_registeredTickables[i]);
            }
            _registeredTickables.Clear();

            for (int i = _ownedDisposables.Count - 1; i >= 0; i--)
            {
                try { _ownedDisposables[i].Dispose(); }
                catch (Exception ex) { UnityEngine.Debug.LogException(ex); }
            }

            _ownedDisposables.Clear();
            _registrations.Clear();
            _orderedRegistrations.Clear();
            _parent?._children.Remove(this);
        }

        private void AddRegistration(Registration reg, bool replaceExisting)
        {
            if (!_registrations.TryGetValue(reg.ContractType, out var list))
            {
                list = new List<Registration>(1);
                _registrations[reg.ContractType] = list;
            }
            else if (replaceExisting)
            {
                for (int i = 0; i < list.Count; i++)
                    _orderedRegistrations.Remove(list[i]);
                list.Clear();
            }

            list.Add(reg);
            _orderedRegistrations.Add(reg);
            Version++;
        }

        /// <summary>
        /// Resolves a service and reports whether the result may be cached by the caller:
        /// true only for a singleton registered directly in this container (never for transients or parent-scope services).
        /// </summary>
        internal bool TryResolveCacheable<T>(out T service, out bool cacheable) where T : class
        {
            ThrowIfDisposed();
            cacheable = false;
            if (_registrations.TryGetValue(typeof(T), out var list) && list.Count > 0)
            {
                var reg = list[list.Count - 1];
                if (reg.Lifetime == Lifetime.Singleton)
                {
                    service = (T)GetOrCreateSingleton(reg);
                    cacheable = true;
                    return true;
                }

                service = (T)reg.Factory(this);
                return true;
            }

            if (_parent != null && _parent.TryResolveInternal(typeof(T), out var raw))
            {
                service = (T)raw;
                return true;
            }

            service = null;
            return false;
        }

        private bool TryResolveInternal(Type type, out object instance)
        {
            if (_registrations.TryGetValue(type, out var list) && list.Count > 0)
            {
                var reg = list[list.Count - 1];
                instance = reg.Lifetime == Lifetime.Singleton
                    ? GetOrCreateSingleton(reg)
                    : reg.Factory(this);
                return true;
            }

            if (_parent != null)
                return _parent.TryResolveInternal(type, out instance);

            instance = null;
            return false;
        }

        private void CollectAllInternal<T>(Type type, List<T> buffer) where T : class
        {
            _parent?.CollectAllInternal(type, buffer);

            if (_registrations.TryGetValue(type, out var list))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var reg = list[i];
                    var obj = reg.Lifetime == Lifetime.Singleton
                        ? GetOrCreateSingleton(reg)
                        : reg.Factory(this);

                    if (obj is T typed && !buffer.Contains(typed))
                        buffer.Add(typed);
                }
            }
        }

        private object GetOrCreateSingleton(Registration reg)
        {
            if (reg.Instance != null) return reg.Instance;

            if (!_resolvingStack.Add(reg.ContractType))
                throw new InvalidOperationException(
                    $"[ServiceContainer] Circular dependency detected while resolving '{reg.ContractType.FullName}'.");

            try
            {
                var created = reg.Factory(this);
                reg.Instance = created;

                if (reg.OwnsLifetime && created is IDisposable d && !_ownedDisposables.Contains(d))
                    _ownedDisposables.Add(d);

                return created;
            }
            finally
            {
                _resolvingStack.Remove(reg.ContractType);
            }
        }

        /// <summary>
        /// Instantiate a non-registered class (e.g. Presenter or FSM State) with automatic constructor injection.
        /// </summary>
        public T Create<T>() where T : class
        {
            ThrowIfDisposed();
            return (T)BuildAutoWireFactory(typeof(T))(this);
        }

        private static readonly Dictionary<Type, Func<IServiceScope, object>> k_AutoWireCache = new(32);

        /// <summary>Same lookup the reflection auto-wire path uses for a constructor parameter; exposed for generated factories.</summary>
        internal bool TryResolveForInjection(Type type, out object instance) => TryResolveInternal(type, out instance);

        private static Func<IServiceScope, object> BuildAutoWireFactory(Type implType)
        {
            if (k_AutoWireCache.TryGetValue(implType, out var cached))
                return cached;

            // Prefer the factory emitted at compile time by the GameCore source generator: no reflection, IL2CPP-stripping safe.
            if (GeneratedFactories.TryGet(implType, out var generated))
            {
                k_AutoWireCache[implType] = generated;
                return generated;
            }

            var ctors = implType.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            if (ctors.Length == 0)
                throw new InvalidOperationException(
                    $"[ServiceContainer] Type '{implType.FullName}' has no public constructor. " +
                    "If this only happens in IL2CPP builds, the constructor was removed by Managed Code Stripping: " +
                    "add [UnityEngine.Scripting.Preserve] to it, list the type in a link.xml, or register it with an explicit factory (RegisterSingleton).");

            // Pick the public constructor with the most parameters (standard DI convention)
            ConstructorInfo bestCtor = ctors[0];
            ParameterInfo[] bestParams = bestCtor.GetParameters();
            for (int i = 1; i < ctors.Length; i++)
            {
                var p = ctors[i].GetParameters();
                if (p.Length > bestParams.Length)
                {
                    bestCtor = ctors[i];
                    bestParams = p;
                }
            }

            Func<IServiceScope, object> factory = scope =>
            {
                if (bestParams.Length == 0)
                    return bestCtor.Invoke(Array.Empty<object>());

                var container = scope as ServiceContainer;
                var args = new object[bestParams.Length];
                for (int i = 0; i < bestParams.Length; i++)
                {
                    var param = bestParams[i];
                    if (container != null && container.TryResolveInternal(param.ParameterType, out var resolved))
                    {
                        args[i] = resolved;
                    }
                    else if (param.HasDefaultValue)
                    {
                        args[i] = param.DefaultValue;
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            $"[ServiceContainer] Cannot auto-wire parameter '{param.Name}' ({param.ParameterType.Name}) for '{implType.Name}'. Register it first.");
                    }
                }
                return bestCtor.Invoke(args);
            };

            k_AutoWireCache[implType] = factory;
            return factory;
        }

        private void ThrowIfDisposed()
        {
            if (_isDisposed)
                throw new ObjectDisposedException(nameof(ServiceContainer));
        }
    }
}
