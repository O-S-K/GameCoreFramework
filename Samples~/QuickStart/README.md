# Quick Start (10 minutes)

The smallest useful GameCore project: one bootstrapper, one service, one event, one save file.
No prefabs, no ScriptableObjects, no UI.

## Run it

1. Import this sample (Package Manager > GameCore Modular Framework > Samples > Quick Start).
2. Create an empty scene.
3. Add an empty GameObject and add the `QuickStartBootstrapper` component to it.
4. Press Play and watch the Console.

You get one coin per second. Every 5 coins the total is saved. Stop, press Play again, and the count resumes from the save.

## What the code shows (`QuickStartBootstrapper.cs`)

| Step | Code | What it does |
|---|---|---|
| Register | `ConfigureRoot(ServiceContainer container)` | Lists the services of the game. `container.Install(...)` adds a framework module, `container.Register<T>()` adds your own class. |
| Inject | `CoinService(IEventBus events)` | Constructor parameters are resolved by the container. You never call `new CoinService(...)`. |
| Tick | `CoinService : ITickable` | The container calls `Tick(deltaTime)` every frame. No `MonoBehaviour.Update`. |
| Events | `struct CoinsChanged : IEvent` | `Publish` / `Subscribe` through `Core.Events`. Events are structs, so publishing allocates nothing. |
| Save | `Core.Storage.LoadAsync` / `SaveAsync` | Async JSON save files with a default value when no save exists yet. |
| Start | `OnBootCompletedAsync` | Runs once everything is created. This is where the game starts. |

## Where to go next

- Add more modules in `ConfigureRoot`: `PoolingModuleInstaller`, `UIModuleInstaller`, `AudioModuleInstaller`, `SceneModuleInstaller`.
  The three demo samples show each one in a real game loop.
- Encrypt saves: pass a passphrase to `StorageModuleInstaller`, or better, register an `ISaveKeyProvider`
  so the key is not stored in a scene. Then save with `StorageOptions.Secure()`.
- Shipping with IL2CPP: read `Docs~/IL2CPP.md`.
