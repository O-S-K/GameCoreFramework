# GameCore Modular Framework

**English** · [Tiếng Việt](README.vi.md)

Lightweight and usable within a minute (`Core.*` + `GameCoreRoot` + `container.Register<T>()`), yet clean and solid enough to scale to **large games and multiple Unity projects (2022.3 / Unity 6+)**.

👉 **Get started in 1 minute**: see [CHEATSHEET.md](CHEATSHEET.md) · **Guide for AI agents**: see [SKILL.md](SKILL.md) · **Companion packages (Debug, Security, UI Animation, UI Particle, Tutorial)**: see [PACKAGES.md](PACKAGES.md)

## Requirements
- Unity `2022.3+` / `Unity 6`
- `UniTask` (`com.cysharp.unitask`) — **required, must be installed separately** (see "Installation" below), `Newtonsoft.Json` (installed automatically with the package).
- *(Optional)* `Addressables` (`com.unity.addressables` ≥ 1.19): when installed, `GAMECORE_ADDRESSABLES` is enabled automatically; otherwise `ResourcesAssetProvider` + `UnitySceneLoader` are used.
- *(Optional)* `DOTween` (add the `GAMECORE_DOTWEEN` define), `Burst` (enables `GAMECORE_BURST_ENABLED` automatically).
- **Zero dependency on Odin Inspector**.

## Installation
Add to your project's `Packages/manifest.json` (UniTask must be present first, otherwise the `GameCore.*` assemblies fail to compile):

```json
{
  "dependencies": {
    "com.cysharp.unitask": "https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask",
    "com.gamecore.framework": "https://github.com/O-S-K/GameCoreFramework.git"
  }
}
```

To pin a version instead of following `main`, append a tag to the URL, for example `https://github.com/O-S-K/GameCoreFramework.git#v0.9.0`. Change history: [CHANGELOG.md](CHANGELOG.md). Installing companion packages: [PACKAGES.md](PACKAGES.md).

**IL2CPP builds:** classes registered with `container.Register<T>()` / `Core.Create<T>()` need `[Preserve]` on their constructor when Managed Stripping is set to Medium/High — see [Docs~/IL2CPP.md](Docs~/IL2CPP.md).

## Quick start (10 minutes)

Import the **Quick Start** sample (Package Manager > GameCore Modular Framework > Samples), create an empty scene, add a GameObject
with `QuickStartBootstrapper`, then press Play. The whole setup lives in one file:

```csharp
public sealed class QuickStartBootstrapper : AppBootstrapper
{
    protected override void ConfigureRoot(ServiceContainer container)
    {
        container.Install(new StorageModuleInstaller()); // adds Core.Storage
        container.Register<CoinService>();               // constructor auto-injected, auto-ticked if it is ITickable
    }

    protected override async UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)
    {
        var save = await Core.Storage.LoadAsync("quickstart", new QuickStartSave(), ct: ct);
        Core.Get<CoinService>().SetCoins(save.Coins);
        Core.Events.Subscribe<CoinsChanged>(e => Debug.Log($"Coins: {e.Total}"));
    }
}
```

A step-by-step explanation is in `Samples~/QuickStart/README.md`. The three demos (FPS Arena, Survivor.io, Match-3) show how to use Pool, UI, Audio and Scene in a complete game.

## Editor tools

Open `GameCore > Dashboard (Hub)` (Ctrl+Alt+G). Each tool can also be opened as its own window from the `GameCore > <Module> > ... (Window)` menu.

| Tool | Use it to |
|---|---|
| Setup & Generators | Scene checklist with one-click fixes, create and assign catalogs, generate a Bootstrapper / Save data / Service, install companion packages. |
| Storage (Save Data) | See where saves are stored, read and edit them (automatic decryption + decompression), Format / Validate / Find, restore `.bak` files, delete saves and PlayerPrefs. |
| Audio | Manage every `AudioLibrarySO`: edit each entry, preview in the Editor, add clips in bulk, assign mixers, live mixer while the game runs, generate id constants. |
| Audio Editor | Edit the clips of one sound on their waveform: trim, fades, delay, pan, pitch, effects, automation, how the next clip is picked. Non-destructive; "Save as .wav" renders a new file. |
| Pools | Monitor each pool live (active / total / peak / memory), get prewarm hints, edit `PoolCatalogSO`. |
| UI Views | Manage `UICatalogSO`, open/close views while the game runs, create a View + Presenter + prefab in one step. |
| Events | Count and log events while the game runs, see who is subscribed, publish test events, generate new event structs. |

### Game settings pages (`[GameCoreSettings]`)

No Editor code is needed for your game's settings/data panels: put the attribute on a ScriptableObject and the Hub builds the page.

```csharp
[GameCoreSettings("Game/Quest", Order = 10, DefaultAssetPath = "Assets/_Game/Data/Quest/QuestCardSettings.asset")]
public sealed class QuestCardSettings : ScriptableObject { ... }
```

- All classes with the same path (`"Game/Quest"`) share one page; each asset is a card with an embedded inspector, its path, and Ping / Select.
- The first part of the path picks the sidebar group (Game, Core, UI, Packages…); without a group, classes in `Assets/` go to GAME and classes in packages go to PACKAGES.
- A class without an asset shows a "Create" card. The page's search box also matches field names.
- Right-click a page in the sidebar (or use the "Pin to top" button) to pin it to the PINNED group; click a group header to collapse it.
- As with any ScriptableObject, the class must be in a `.cs` file with the same name.

Game code stays in the game: GameCore only provides the attribute and the shared page. Other packages can add their own pages through `IGameCoreDashboardTabProvider`.

Encrypted saves: enter the passphrase, click **From scene**, or enter Play Mode to let the tool use the running game's own key.
The passphrase is kept only for the current Editor session and is never written to disk.

## Four compact assemblies
1. `GameCore.Core` — the `Core.*` facade, scoped `ServiceContainer` (with 1-line `Register<T>()`), `TickRunner` (Scaled + Unscaled), `TimeService`, `EventBus` (0-GC structs + sticky), `ReactiveValue`/`ReactiveList`, `AsyncStateMachine`, `AsyncBootPipeline`, `LogService`, and all interfaces (`GameCore.Abstractions`).
2. `GameCore.Modules` — `GameCoreRoot` (a single Inspector to toggle 6 modules), `Assets` (Addressables RefCount + Single-Flight + `AssetScope`), `Pooling` (`RecycleOldest` + Spread Prewarm + Groups), `Storage` (Json/Xml/Raw × Persistent/Cache/Custom/PlayerPrefs/WebGL × GZip × AES-256 + HMAC (PBKDF2-derived keys) × Backup + `AutoSaveService`), `Scene` (Single+Additive + Addressables), `UI` (`UIRoot` with the standard 0/1 setup + iPad, MVP `UIPresenterBase`, Priority Popup Queue, `GoBackAsync`, `VirtualScrollView`), `Audio` (BGM Cross-fade, Cooldown/Polyphony, 3D Spatial, AudioMixer).
3. `GameCore.UI.DOTween` — optional DOTween adapter.
4. `GameCore.Editor` — **`GameCore → Quick Setup Scene`** (1-Click) + **`GameCore → Runtime Inspector & Setup`**.

## License
[MIT](LICENSE.md)
