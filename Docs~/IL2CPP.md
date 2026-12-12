# IL2CPP & Managed Code Stripping

## Source generator (default protection)

The package ships a Roslyn source generator. For every type that reaches the container through a generic call
(`container.Register<T>()`, `Register<TContract, TImpl>()`, `Create<T>()`, `Core.Create<T>()`, `BindPresenter<TView, TPresenter>()`)
it generates a factory that calls the constructor directly. IL2CPP then sees the constructor being used, so Managed Code Stripping
keeps it, and the container does not reflect at boot.

You still need `[Preserve]` or `link.xml` (below) for the cases the generator cannot cover:

- private or protected nested classes (generated code cannot name them);
- types registered through a non-generic or indirect call the generator cannot see;
- projects on a Unity version that does not load Roslyn source generators.

`GeneratedFactories.IsRegistered(typeof(MyService))` tells you at runtime whether a type got a generated factory.

`ServiceContainer` has two kinds of registration:

| API | Reflection | Stripping-safe |
| --- | --- | --- |
| `RegisterSingleton(factory)`, `RegisterTransient(factory)`, `RegisterInstance(obj)`, `RegisterSingleton<TContract, TImpl>()` (`new()`) | none | always |
| `Register<T>()`, `Register<TContract, TImpl>()`, `Create<T>()`, `Core.Create<T>()` | reads the constructor once per type, then caches | only if the constructor survives stripping |

With **Managed Stripping Level = Medium or High**, the linker removes constructors that are never called
directly from code. An auto-wired class is only ever constructed through reflection, so its constructor is a
candidate for removal. When that happens the container throws at boot:

```
[ServiceContainer] Type 'MyGame.InventoryService' has no public constructor. If this only happens in IL2CPP builds, ...
```

The failure is at registration time (not on first use), so one launch of a device build is enough to catch it.
Keep `Validate Container On Boot` enabled on your `AppBootstrapper`.

## Fix — pick one

**1. `[Preserve]` on the constructor (recommended, lives next to the code)**

```csharp
using UnityEngine.Scripting;

public sealed class InventoryService : IInventoryService
{
    [Preserve]
    public InventoryService(IStorageService storage, IEventBus events) { ... }
}
```

**2. `link.xml` for a whole assembly or namespace**

Copy `Docs~/link.xml.sample` to `Assets/link.xml` (put it under `Assets/`; a `link.xml` shipped inside a
package is not reliably picked up) and list the assemblies that contain your auto-wired services.

**3. Explicit factory (zero reflection)**

```csharp
container.RegisterSingleton<IInventoryService>(s =>
    new InventoryService(s.Resolve<IStorageService>(), s.Resolve<IEventBus>()));
```

## Notes

- Lower stripping levels remove less code, so the problem may not show up there — but always confirm with a real IL2CPP device build at the stripping level you ship.
- Services you resolve through `Core.*` — resolving never uses reflection.
- The framework's own services: every built-in installer uses explicit factories.
