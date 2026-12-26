---
name: gamecore-scene
description: How to load single/multi scenes (BuildSettings or Addressables) with minDuration, activation gates, progress reporting, and Scene lifecycle events.
---

# GameCore.Scene Skill

## Setup
```csharp
container.Install(new SceneModuleInstaller(useAddressables: false)); // true = AddressablesSceneLoader
```

## Usage (Scene Director Flow)
```csharp
// 1. Optional global Loading / Fade Transition (ISceneTransition: OnBeforeLoadAsync -> OnProgress -> OnAfterLoadAsync)
Core.Scene.SetDefaultTransition(myFadeLoadingTransition);

// 2. Load Single scene (auto-prevents duplicate clicks via IsLoading, defers activation until minDuration finishes!)
await Core.Scene.LoadSingleAsync("BattleArena", minDuration: 0.8f, progress, ct);

// 3. Reload current scene in 1 line
await Core.Scene.ReloadCurrentAsync(minDuration: 0.5f, ct: ct);

// 4. Multi-scene (1 Single + Additive Lighting/Environment) with custom transition & ActiveScene switch
var req = new SceneLoadRequest()
    .Add("World_Map", SceneLoadMode.Single)
    .Add("World_Lighting", SceneLoadMode.Additive)
    .WithActiveScene("World_Map")
    .WithMinDuration(1.0f)
    .WithTransition(bossCurtainTransition); // or .WithoutTransition() for silent background Additive load

await Core.Scene.LoadAsync(req, progress, ct);
```

Cancelling `ct` stops the wait, not the load: Unity cannot cancel a scene load, so a scene that was already loading still activates.

## Events Automatically Published on `IEventBus`
- `SceneUnloadingEvent` — triggers cleanup in `PrefabPoolService` (scene-bound groups) and `UIService` (`IsSceneBound` views).
- `SceneLoadingEvent` — carries normalized `[0..1]` progress for loading bars.
- `SceneLoadedEvent` (sticky) — emitted once activation completes.
