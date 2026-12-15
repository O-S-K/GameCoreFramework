# GameCore Framework — 1-Minute Cheat Sheet

**English** · [Tiếng Việt](CHEATSHEET.vi.md)

Read this one page and you can use the framework in any new Unity project.

---

## 1. Set up a new scene (5 seconds)
1. In the Unity Editor, choose the menu: **`GameCore → Quick Setup Scene (Portrait / Landscape)`**
   → Creates `=== GAMECORE ===` (`GameCoreRoot`), `=== UI ROOT ===` (`UIRoot`, which adjusts Canvas `0` / `1` and detects iPad), and an `EventSystem`.
2. Drag `UICatalogSO`, `AudioLibrarySO` and `PoolCatalogSO` into `GameCoreRoot` (or create them quickly in **`GameCore → Runtime Inspector & Setup`**).
3. Attach a `MyGameBootstrapper : AppBootstrapper` script to `=== GAMECORE ===` to register your game's own services:

```csharp
using GameCore;
using GameCore.Kernel;

public sealed class MyGameBootstrapper : AppBootstrapper
{
    protected override void ConfigureRoot(ServiceContainer c)
    {
        // 1-line constructor auto-injection — NO verbose lambdas needed!
        c.Register<MyInventoryService>();
        c.Register<IMyQuestService, MyQuestService>();
    }
}
```

---

## 2. Call Core systems from anywhere (type `Core.` to see everything!)

```csharp
using GameCore;
using GameCore.Abstractions;

// 1. UI (Multi-Canvas 0/1 + iPad + 1-line Presenter auto-wiring + Backdrop + Shorthands)
Core.UI.BindPresenter<ShopView, ShopPresenter>();
Core.UI.Open<ShopView>(model);                             // One line (no .Forget() needed!)
await Core.UI.PreloadAsync<ShopView>();                    // Preload a heavy popup
var shop = Core.UI.Get<ShopView>();                        // Or Core.UI.TryGet<ShopView>(out var s)
await Core.UI.EnqueueAsync<RewardPopup>(reward, priority: 100);
Core.UI.ClearPopupQueue();
await Core.UI.GoBackAsync();                               // Back: Popup -> Screen (reattaches the previous Presenter & Model!)

// 2. Audio (2D / 3D / Follow a Transform / Random Variations / Master Volume)
Core.Audio.PlayMusic("bgm_battle", crossFadeSeconds: 0.6f);
Core.Audio.Play("sfx_click");                                // 2D
Core.Audio.PlayAtPosition("sfx_explosion", hitPos);          // 3D at a position
var engine = Core.Audio.PlayClipAttached(engineClip, carTf,  // 3D following an object + control handle
    new AudioPlayOptions { Channel = AudioChannel.Sfx, Loop = true, SpatialBlend = 1f, MaxDistance = 40f });
engine.Stop(fadeOutSeconds: 0.3f);                           // Safe stop (pool-safe)
Core.Audio.SetMasterVolume(0.8f);                            // Set the master volume (saved automatically)

// 3. Pooling (Sync Prefab, Sync Key from PoolCatalogSO, or Async Addressables)
var bullet = Core.Pool.Spawn(bulletPrefab, pos);                  // One line!
var vfx = Core.Pool.Spawn("vfx_hit", hitPos);                     // Sync, by a key declared in PoolCatalogSO!
Core.Pool.DespawnAfter(vfx, 1.2f);                                // Supports both GameObject and Component
Core.Pool.DespawnGroup("Bullets");                                // Or Core.Pool.DespawnAll();
Core.Pool.TryGetStats("vfx_hit", out var stats);                  // Check Active/Inactive counts

// 4. Save / Load (AES-256 + HMAC tamper protection, ThreadPool, multi-slot Auto-Save, Cloud Export/Import)
var slot1 = StorageOptions.Slot(1);                                               // PersistentData/Slot_1 + GZip + AES-HMAC + .bak
var data = await Core.Storage.LoadAsync("profile", new ProfileData(), slot1);
if (Core.Storage.TryLoad<ProfileData>("profile", out var existing, slot1)) { }   // Tells whether a save exists
Core.AutoSave.MarkDirty("profile", () => data, slot1);                           // Flushes on Pause/Quit (multi-slot safe)
Core.Storage.Save("settings", cfg, StorageOptions.Prefs());                      // Save to PlayerPrefs
Core.Storage.DeleteAll(slot1);                                                   // Wipe one slot (New Game)
byte[] cloudBlob = Core.Storage.ExportRawBytes("profile", slot1);                // Upload straight to Cloudflare/PlayFab!

// 5. EventBus (0-GC structs + Sticky)
Core.Events.Publish(new EnemyKilledEvent(enemyId));
_subs.Add(Core.Events.Subscribe<EnemyKilledEvent>(OnEnemyKilled));

// 6. Time & Pause (Gameplay and UI are separate)
Core.Time.SetPaused(true);
Core.Time.SetTimeScale(0.25f); // Slow-mo!
Core.Time.ScheduleAfter(1.5f, () => Core.Time.SetTimeScale(1f), useUnscaledTime: true);

// 7. Scene Director, Assets & Web / Cloudflare R2
Core.Scene.SetDefaultTransition(myLoadingCurtain);                      // Plug in an ISceneTransition (Fade / Loading Screen)
await Core.Scene.LoadSingleAsync("BattleScene", minDuration: 0.8f);     // Blocks overlapping loads (IsLoading) + lasts at least 0.8s!
await Core.Scene.ReloadCurrentAsync(minDuration: 0.5f);                 // Replay the current level in one line!
await Core.Assets.UpdateCatalogsAsync();                                // Hot-update the Addressables catalog from Cloudflare R2
using var assetScope = Core.Assets.CreateScope();                       // Releases all assets + web images when the scope ends!
var boss = await assetScope.InstantiateAsync<Enemy>("boss_prefab", pos, Quaternion.identity);
var cfg = await Core.Web.GetJsonAsync<LiveCfg>("https://cdn.game.com/cfg.json", WebRequestOptions.Cached(600));
var banner = await Core.Web.LoadSpriteAsync("https://cdn.game.com/banner.png", assetScope, WebRequestOptions.Cached(86400));

// 8. Get your own services, ConfigRepository (JSON/SO), colored logs, or create FSM states
var inv = Core.Get<MyInventoryService>();
fsm.AddState(Core.Create<MyBattleState>());
var weapons = new ConfigRepository<string, WeaponConfig>();
weapons.LoadFromJson(jsonText); // Or pass a ScriptableObject list directly!
Core.Log.Info("Match started!", "Combat"); // Colors the [Combat] tag in the Editor, lowers the level to Warning in Release!
```

---

## 3. Three golden rules (remember these and your code stays tidy)
1. **Simple popups**: a single `MyPopup : UIViewBase<MyModel>` file calling `Core.*` directly is enough — **no Presenter needed**. Only split out a `UIPresenterBase<TView, TModel>` for complex screens that need their own unit tests.
2. **Something that happens once** (*a shot fired, an enemy killed, a level won*) → `Core.Events.Publish(new ...)`. **State that is displayed continuously** (*HP, Gold, Level*) → `ReactiveValue<T>`.
3. **1 `MonoBehaviour` = 1 `.cs` file with the same name** (so Unity serializes prefabs without Missing Script errors) and **never use `??` on a `UnityEngine.Object`** (use `if (x == null)`).
