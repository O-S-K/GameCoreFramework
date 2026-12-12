---
name: gamecore-kernel
description: How to use GameCore.Kernel primitives: ServiceContainer (Scoped DI), TickRunner, ITimeService, struct EventBus, ReactiveValue/ReactiveList, AsyncStateMachine, AsyncBootPipeline, and LogService.
---

# GameCore.Kernel Skill

## 1. Scoped DI (`ServiceContainer`, `AppBootstrapper`, `SceneScopeBootstrapper`)
- Inherit `AppBootstrapper` once in your Boot scene and override `ConfigureRoot(ServiceContainer container)`.
- Inherit `SceneScopeBootstrapper` for per-scene gameplay scopes — all services registered there are automatically disposed in LIFO order when the scene unloads.
- Use `IModuleInstaller` per feature to avoid Git merge conflicts in Bootstrapper.

```csharp
container
    .Install(new AssetsModuleInstaller(useAddressables: true))
    .RegisterSingleton<IMyService>(s => new MyService(s.Resolve<IEventBus>(), s.Resolve<ITimeService>()))
    .RegisterCollectionItem<ISaveMigrator>(_ => new ProfileV1ToV2Migrator());
```
- `container.Validate()` checks for missing dependencies & circular graphs at boot.
- `Register<T>()` / `Create<T>()` auto-wiring reads the constructor via reflection once per type (cached). On IL2CPP with Managed Stripping Medium/High, put `[UnityEngine.Scripting.Preserve]` on that constructor or use a factory registration — see `Docs~/IL2CPP.md`.
- `Core.*` and `Core.Get<T>()` cache resolved singletons per container (invalidated automatically on re-registration, disposal, or a new root), so they are safe in hot paths. Still prefer constructor injection in pure-C# services so dependencies stay visible and testable.
- Services implementing `IInitializable`, `IAsyncInitializable`, `ITickable`, `IUnscaledTickable`, `IFixedTickable`, `ILateTickable`, `IDisposable` are wired automatically.

## 2. Tick & Time (`ITickable`, `IUnscaledTickable`, `ITimeService`)
- Use `ITickable` for gameplay (stops when `_time.SetPaused(true)` or `_time.SetTimeScale(0f)`).
- Use `IUnscaledTickable` for UI timers, audio fades, debounce timers (keeps running during pause!).
- Use `_time.ScheduleAfter(delay, cb)` / `_time.ScheduleInterval(interval, cb)` — returns `IDisposable`, add to `SubscriptionBag`.

## 3. Zero-Alloc Struct EventBus (`IEventBus`, `SubscriptionBag`)
- Events MUST be `readonly struct` implementing `IEvent`.
- Use `sticky: true` for state snapshots (e.g. `GoldChangedEvent`) so late subscribers receive the last value via `replayLast: true`.
- ALWAYS store the returned `IDisposable` in a `SubscriptionBag` and dispose on close/destroy.

```csharp
public readonly struct EnemyKilledEvent : IEvent
{
    public readonly int EnemyId;
    public EnemyKilledEvent(int id) => EnemyId = id;
}

_bus.Publish(new EnemyKilledEvent(10), sticky: false);
_subs.Add(_bus.Subscribe<EnemyKilledEvent>(OnEnemyKilled));
```

## 4. Reactive State (`ReactiveValue<T>`, `ReactiveList<T>`, `ReactiveDictionary<K,V>`)
- Code-first, zero-reflection reactive state for shared HUD/inventory data.
- `ReactiveList<T>.AddRange(...)` emits a single `CollectionChangeOp.Reset` struct event (0 GC).
- Expose `IReadOnlyReactiveValue<T>` publicly and keep `ReactiveValue<T>` private inside the owning service.

## 5. Async State Machine (`AsyncStateMachine`, `IState`, `IState<TPayload>`)
- Register states explicitly via `fsm.AddState(new MyState(...))`.
- Transitions are `await fsm.ChangeStateAsync<CombatState>(ct)` or with payload `await fsm.ChangeStateAsync<LevelState, int>(levelId, ct)`.
- Active state automatically receives `Tick`, `FixedTick`, and `LateTick` if it implements those interfaces.

## 6. Boot Pipeline (`AsyncBootPipeline`, `IBootStep`, `ParallelBootStep`)
- Use for multi-step startup with weighted progress (`BootProgressEvent`) and automatic retries.
- Group independent tasks with `.AddParallel("Warmup", stepA, stepB)`.
