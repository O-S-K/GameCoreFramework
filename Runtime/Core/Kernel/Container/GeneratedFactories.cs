using System;
using System.Collections.Generic;

namespace GameCore.Kernel
{
    /// <summary>
    /// Registry of compile-time generated constructor factories.
    /// <para>
    /// The GameCore source generator emits one factory per type passed to <c>container.Register&lt;T&gt;()</c>,
    /// <c>Register&lt;TContract, TImpl&gt;()</c>, <c>Create&lt;T&gt;()</c> or <c>BindPresenter&lt;TView, TPresenter&gt;()</c>.
    /// Each factory is plain C# (<c>new Foo(arg0, arg1)</c>), so IL2CPP sees the constructor being used and Managed
    /// Code Stripping can no longer remove it, and no reflection runs at boot.
    /// </para>
    /// When no factory was generated for a type (private nested class, generator disabled, non-generic call),
    /// <see cref="ServiceContainer"/> falls back to the reflection path exactly as before.
    /// </summary>
    public static class GeneratedFactories
    {
        private static readonly Dictionary<Type, Func<IServiceScope, object>> s_factories = new(64);
        private static readonly object s_gate = new();

        /// <summary>Number of generated factories currently registered.</summary>
        public static int Count
        {
            get { lock (s_gate) return s_factories.Count; }
        }

        /// <summary>Called by generated code. Registering the same type again replaces the previous factory.</summary>
        public static void Register(Type implementationType, Func<IServiceScope, object> factory)
        {
            if (implementationType == null) throw new ArgumentNullException(nameof(implementationType));
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            lock (s_gate) s_factories[implementationType] = factory;
        }

        public static bool IsRegistered(Type implementationType)
        {
            if (implementationType == null) return false;
            lock (s_gate) return s_factories.ContainsKey(implementationType);
        }

        internal static bool TryGet(Type implementationType, out Func<IServiceScope, object> factory)
        {
            lock (s_gate) return s_factories.TryGetValue(implementationType, out factory);
        }

        /// <summary>Called by generated code for a constructor parameter without a default value.</summary>
        public static T Arg<T>(IServiceScope scope, string parameterName, Type owner)
        {
            if (scope is ServiceContainer container && container.TryResolveForInjection(typeof(T), out object resolved))
                return (T)resolved;

            throw new InvalidOperationException(
                $"[ServiceContainer] Cannot auto-wire parameter '{parameterName}' ({typeof(T).Name}) for '{owner.Name}'. Register it first.");
        }

        /// <summary>Called by generated code for a constructor parameter that declares a default value.</summary>
        public static T ArgOrDefault<T>(IServiceScope scope, T defaultValue)
        {
            if (scope is ServiceContainer container && container.TryResolveForInjection(typeof(T), out object resolved))
                return (T)resolved;
            return defaultValue;
        }
    }
}
