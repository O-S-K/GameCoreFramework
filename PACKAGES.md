# The GameCore ecosystem: what each package does and how to install it

**English** · [Tiếng Việt](PACKAGES.vi.md)

GameCore consists of **one core framework** and several **companion packages**, each in its own repository. Install only what your game needs.

| Package | What it does | Needs GameCoreFramework? | Minimum Unity | Version |
|---|---|---|---|---|
| [GameCoreFramework](https://github.com/O-S-K/GameCoreFramework) `com.gamecore.framework` | Core: DI container, boot, UI, Audio, Storage (encrypted saves), Pool, Scene, Assets, Data Tables (CSV/Sheet, A/B), Web, Events, Time, Performance, GameCore Hub | — | 2022.3 | 0.9.0 |
| [GameCoreDebug](https://github.com/O-S-K/GameCoreDebug) `com.gamecore.debug` | In-game debug overlay (FPS/RAM, console, `[DebugCommand]` cheats, live service inspection) + Debug Filter for the Editor Console | Required | 6000.0 | 1.0.0 |
| [GameCoreSecurity](https://github.com/O-S-K/GameCoreSecurity) `com.gamecore.security` | Memory tampering protection (`ProtectedInt/Float/Long`), Addressables bundle encryption, package integrity checks, Release build wizard with Obfuz | Required | 2022.3 | 1.0.0 |
| [GameCoreUIAnimation](https://github.com/O-S-K/GameCoreUIAnimation) `com.gamecore.uianimation` | Zero-GC UI animation: timeline, spring, presets, Edit Mode preview, button juice; automatically provides transitions for GameCore UI | Required | 6000.0 | 2.1.0 |
| [GameCoreUIParticle](https://github.com/O-S-K/GameCoreUIParticle) `com.gamecore.uiparticle` | Particles rendered with uGUI (no extra camera/canvas), 12 styles of coins flying to the wallet, number counters, "+N", style assets | No (connects automatically when present) | 2022.3 | 0.4.0 |
| [GameCoreTutorial](https://github.com/O-S-K/GameCoreTutorial) `com.gamecore.tutorial` | Tutorials: dimmed overlay with cut-out holes, hand/arrow/drag/swipe pointers, dialogs, asset-based step sequences, checkpoints, triggers, stuck protection | No (connects automatically when present) | 2022.3 | 0.2.0 |
| [GameCoreInput](https://github.com/O-S-K/GameCoreInput) `com.gamecore.input` | Touch, keyboard/mouse and gamepads (Xbox, PlayStation, Switch): device detection, menu focus, button prompts, rebinding, rumble | Required | 2022.3 | 0.1.0 |
| [GameCorePlatform](https://github.com/O-S-K/GameCorePlatform) `com.gamecore.platform` | Achievements, leaderboards, cloud saves and overlay: Steam (through Steamworks.NET), Google Play Games (through Google's plugin), Game Center, local fallback elsewhere | Required | 2022.3 | 0.1.0 |
| [GameCoreDemos](https://github.com/O-S-K/GameCoreDemos) | Sample project: FPS Arena, Survivor.io, Match-3, Quests (uses all the packages above) | — | 6000.3 | — |

Everything has been tested on **Unity 6000.3**. Packages that list 2022.3 as the minimum have not been run on 2022.3 yet.

## Installation

Add to `Packages/manifest.json`, keeping only the lines you need:

```json
{
  "dependencies": {
    "com.cysharp.unitask": "https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask",
    "com.gamecore.framework": "https://github.com/O-S-K/GameCoreFramework.git",

    "com.gamecore.debug": "https://github.com/O-S-K/GameCoreDebug.git",
    "com.gamecore.security": "https://github.com/O-S-K/GameCoreSecurity.git",
    "com.gamecore.uianimation": "https://github.com/O-S-K/GameCoreUIAnimation.git",
    "com.gamecore.uiparticle": "https://github.com/O-S-K/GameCoreUIParticle.git",
    "com.gamecore.tutorial": "https://github.com/O-S-K/GameCoreTutorial.git",
    "com.gamecore.input": "https://github.com/O-S-K/GameCoreInput.git",
    "com.gamecore.platform": "https://github.com/O-S-K/GameCorePlatform.git"
  }
}
```

- **UniTask must be installed separately**, before the framework; otherwise the `GameCore.*` assemblies fail to compile.
- **Security** pulls in Addressables (`com.unity.addressables` 2.0+). Obfuz is optional and can be installed with a button in the wizard.
- **UIParticle** and **Tutorial** also work in projects without GameCore: just drop the UniTask and framework lines.
- **Pinning a version:** append `#v<version>` (the *Version* column above) to the URL, for example
  `https://github.com/O-S-K/GameCoreTutorial.git#v0.2.0`. For a specific commit, use `#<commit>`. With no suffix you get the
  latest `main`. Package Manager also records the commit in use in `packages-lock.json`.
- **Updating:** if you pinned a tag, change the tag in the URL; if you follow `main`, click Update in Package Manager
  or remove that package's entry from `Packages/packages-lock.json`.
- **Editing a package locally:** replace the URL with `file:` pointing to your clone, for example `"file:E:/UnityProjects/GameCoreTutorial"`.

## Choosing packages

| Your game needs | Install |
|---|---|
| A foundation for any game (boot, UI, save, audio, pool, scene) | framework + UniTask |
| Debugging on real devices, cheats for QA | + Debug |
| Memory hack protection, asset protection before a store release | + Security |
| Polished popup/screen motion | + UIAnimation |
| Rewards with flying coins, UI effects | + UIParticle |
| New player onboarding | + Tutorial |
| PC, gamepads, key rebinding | + Input |
| A Steam release | + Platform |

## How the packages connect

No package requires any other package except the framework. When installed together, they connect automatically (through `versionDefines` in the asmdefs):

| When you have | Then |
|---|---|
| UIParticle + framework | `Core.Get<IUIParticleFx>()`, sound on coin arrival through `IAudioService`, events on `IEventBus`, Hub page *Packages › UI Particle* |
| Tutorial + framework | `Core.Get<ITutorialService>()`, tutorial progress saved through `IStorageService`, `TutorialStepStartedEvent` / `TutorialEndedEvent` events, Hub page *Packages › Tutorial* |
| UIAnimation + framework | `IUIService` transitions use UIAnimation animations |
| Security + framework | The save encryption key can come from Security: `new StorageModuleInstaller(GameCoreRoot.RuntimeSaveKeyProvider?.Invoke())` (see Demo 3) |
| UIParticle + Tutorial | The tutorial points at the claim button and coins fly to the wallet when the player taps it (see Demo 4) |

## Settings pages in the Hub

Open **GameCore › Dashboard (Hub)** (Ctrl+Alt+G):

- **PACKAGES group:** the settings page of each installed package (UI Particle, Tutorial…).
- **GAME group:** your game's own settings pages. Put `[GameCoreSettings("Game/<Page>")]` on a ScriptableObject and its page appears automatically (for example *GAME › Quest* in Demo 4).
- **Overview & Setup:** lists the installed GameCore packages and their versions.

## Documentation for each package

Every repository has a `README.md` (usage) and a `SKILL.md` (short notes for people and AI agents writing code). Samples are in
Package Manager › package name › **Samples**.

| Package | Start with |
|---|---|
| Framework | [README](README.md), [CHEATSHEET](CHEATSHEET.md), [CHANGELOG](CHANGELOG.md), *Quick Start (10 minutes)* sample |
| Debug | README › Highlights; *GameCore › Debug* menu |
| Security | README › Features; *GameCore › Security › Setup & Build Wizard (1-Click)* menu |
| UIAnimation | README; *GameCore › UI Animation › Open Timeline Studio Window* menu |
| UIParticle | README › Coin flight styles; *Demo* sample (Coin Lab) |
| Input | README › Quick start |
| Platform | README › Use, Cloud saves |
| Tutorial | README › Quick start, Real-game situations; *Demo* sample (`TutorialDemo.unity`) |
