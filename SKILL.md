---
name: gamecore-framework
description: Master architecture guide and skill index for GameCore Modular Framework (Unity 2022.3/6+, UniTask, Addressables, Newtonsoft.Json). Read CHEATSHEET.md + this file first before creating or modifying features using GameCore.
---

# GameCore Modular Framework — Master AI & Developer Skill

## 4-Assembly Layout (Clean & Simple)
- **`GameCore.Core`** (`Runtime/Core/`): `Core.*` facade, Scoped `ServiceContainer` (with 1-line `Register<T>()` auto-wiring), `TickRunner`, `TimeService`, `AppBootstrapper`, `EventBus`, `Reactive`, `AsyncStateMachine`, `AsyncBootPipeline`, `LogService`, and all service interfaces (`GameCore.Abstractions`).
- **`GameCore.Modules`** (`Runtime/Modules/`): `GameCoreRoot` (single-inspector module configurator), `Assets`, `Pooling`, `Storage`, `Scene`, `UI` (`UIRoot` 0/1+iPad + `VirtualScrollView`), `Audio`.
- **`GameCore.UI.DOTween`** (`Runtime/UI.DOTween/`): Optional DOTween adapter (`GAMECORE_DOTWEEN`).
- **`GameCore.Editor`** (`Editor/`): GameCore Hub (`GameCore -> Dashboard`, Ctrl+Alt+G) with module tools (Setup, Storage, Audio, Pools, UI Views, Events) and `[GameCoreSettings]` pages for a game's ScriptableObject settings.

## Golden Rules (MUST FOLLOW)
1. **Keep it Simple**: Use `Core.*` (`Core.UI`, `Core.Audio`, `Core.Pool`, `Core.Storage`, `Core.AutoSave`, `Core.Events`, `Core.Time`, `Core.Scene`, `Core.Get<T>()`) for straightforward access, or constructor injection with 1-line `container.Register<T>()` for pure-C# testable services.
2. **UI Simplicity**: Simple popups inherit `UIViewBase<TModel>` directly (no Presenter needed). Only add `UIPresenterBase<TView, TModel>` for large complex screens (HUD, Shop, Board).
3. **Canvas Scaling**: NEVER set `CanvasScaler.matchWidthOrHeight = 0.5f`. Always use `UIRoot` (strictly `0` or `1` with iPad/Tablet 4:3 detection).
4. **Unity Safety**: 1 `MonoBehaviour` per `.cs` file matching class name; NEVER use `??` on `UnityEngine.Object`; NEVER use `AppContext` (use `GameCoreContext` or `Core`); NEVER use `FindObjectOfType` (use `FindFirstObjectByType`); Zero Odin in runtime.
5. **Leak-Free Lifecycles**: Always add `EventBus` / `Reactive` subscriptions to `SubscriptionBag` and dispose on close/destroy.

## Quick Reference & Module Skills
- **1-Minute Cheat Sheet**: `CHEATSHEET.md`
- **Kernel**: `Runtime/Core/Kernel/SKILL.md`
- **Abstractions**: `Runtime/Core/Abstractions/SKILL.md`
- **Assets**: `Runtime/Modules/Assets/SKILL.md`
- **Pooling**: `Runtime/Modules/Pooling/SKILL.md`
- **Storage**: `Runtime/Modules/Storage/SKILL.md`
- **Scene**: `Runtime/Modules/Scene/SKILL.md`
- **UI**: `Runtime/Modules/UI/SKILL.md`
- **Audio**: `Runtime/Modules/Audio/SKILL.md`
- **Editor / Hub / `[GameCoreSettings]`**: `Editor/SKILL.md`
- **Reference Demos**: `Samples~/Demo_FPSArena/SKILL.md`, `Samples~/Demo_SurvivorIO/SKILL.md`, `Samples~/Demo_MatchPuzzle/SKILL.md`
