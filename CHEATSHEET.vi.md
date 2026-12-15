# GameCore Framework — 1-Minute Cheat Sheet

[English](CHEATSHEET.md) · **Tiếng Việt**

Đọc đúng 1 trang này là bạn dùng được ngay cho mọi dự án Unity mới.

---

## 1. Setup 1 Scene mới (5 giây)
1. Trong Unity Editor, chọn menu: **`GameCore → Quick Setup Scene (Portrait / Landscape)`**
   → Tự tạo `=== GAMECORE ===` (`GameCoreRoot`), `=== UI ROOT ===` (`UIRoot` tự chỉnh Canvas `0` / `1` + nhận diện iPad), và `EventSystem`.
2. Kéo `UICatalogSO`, `AudioLibrarySO`, `PoolCatalogSO` vào `GameCoreRoot` (hoặc tạo nhanh ở **`GameCore → Runtime Inspector & Setup`**).
3. Gắn script `MyGameBootstrapper : AppBootstrapper` lên `=== GAMECORE ===` để đăng ký service riêng của game:

```csharp
using GameCore;
using GameCore.Kernel;

public sealed class MyGameBootstrapper : AppBootstrapper
{
    protected override void ConfigureRoot(ServiceContainer c)
    {
        // Auto-inject constructor 1 dòng — KHÔNG cần viết lambda dài dòng!
        c.Register<MyInventoryService>();
        c.Register<IMyQuestService, MyQuestService>();
    }
}
```

---

## 2. Gọi hệ thống Core từ bất kỳ đâu (gõ `Core.` là ra hết!)

```csharp
using GameCore;
using GameCore.Abstractions;

// 1. UI (Multi-Canvas 0/1 + iPad + Auto-wire Presenter 1 dòng + Backdrop + Shorthands)
Core.UI.BindPresenter<ShopView, ShopPresenter>();
Core.UI.Open<ShopView>(model);                             // Gọn 1 dòng (không cần .Forget()!)
await Core.UI.PreloadAsync<ShopView>();                    // Nạp trước popup nặng
var shop = Core.UI.Get<ShopView>();                        // Hoặc Core.UI.TryGet<ShopView>(out var s)
await Core.UI.EnqueueAsync<RewardPopup>(reward, priority: 100);
Core.UI.ClearPopupQueue();
await Core.UI.GoBackAsync();                               // Back Popup -> Screen (tự gắn lại Presenter & Model cũ!)

// 2. Audio (2D / 3D / Bám theo Transform / Random Variations / Master Volume)
Core.Audio.PlayMusic("bgm_battle", crossFadeSeconds: 0.6f);
Core.Audio.Play("sfx_click");                                // 2D
Core.Audio.PlayAtPosition("sfx_explosion", hitPos);          // 3D tại tọa độ
var engine = Core.Audio.PlayClipAttached(engineClip, carTf,  // 3D bám theo object + handle điều khiển
    new AudioPlayOptions { Channel = AudioChannel.Sfx, Loop = true, SpatialBlend = 1f, MaxDistance = 40f });
engine.Stop(fadeOutSeconds: 0.3f);                           // Dừng an toàn (pool-safe)
Core.Audio.SetMasterVolume(0.8f);                            // Chỉnh âm lượng tổng (tự lưu)

// 3. Pooling (Sync Prefab, Sync Key từ PoolCatalogSO, hoặc Async Addressables)
var bullet = Core.Pool.Spawn(bulletPrefab, pos);                  // Gọn 1 dòng!
var vfx = Core.Pool.Spawn("vfx_hit", hitPos);                     // Sync theo key đã khai báo trong PoolCatalogSO!
Core.Pool.DespawnAfter(vfx, 1.2f);                                // Hỗ trợ cả GameObject lẫn Component
Core.Pool.DespawnGroup("Bullets");                                // Hoặc Core.Pool.DespawnAll();
Core.Pool.TryGetStats("vfx_hit", out var stats);                  // Kiểm tra Active/Inactive count

// 4. Save / Load (AES-256 + HMAC chống sửa file, ThreadPool, Auto-Save đa slot, Cloud Export/Import)
var slot1 = StorageOptions.Slot(1);                                               // PersistentData/Slot_1 + GZip + AES-HMAC + .bak
var data = await Core.Storage.LoadAsync("profile", new ProfileData(), slot1);
if (Core.Storage.TryLoad<ProfileData>("profile", out var existing, slot1)) { }   // Phân biệt có/chưa có save
Core.AutoSave.MarkDirty("profile", () => data, slot1);                           // Tự flush khi Pause/Quit (an toàn đa slot)
Core.Storage.Save("settings", cfg, StorageOptions.Prefs());                      // Lưu PlayerPrefs
Core.Storage.DeleteAll(slot1);                                                   // Xóa sạch 1 slot (New Game)
byte[] cloudBlob = Core.Storage.ExportRawBytes("profile", slot1);                // Đẩy thẳng lên Cloudflare/PlayFab!

// 5. EventBus (Struct 0-GC + Sticky)
Core.Events.Publish(new EnemyKilledEvent(enemyId));
_subs.Add(Core.Events.Subscribe<EnemyKilledEvent>(OnEnemyKilled));

// 6. Time & Pause (Tách Gameplay vs UI)
Core.Time.SetPaused(true);
Core.Time.SetTimeScale(0.25f); // Slow-mo!
Core.Time.ScheduleAfter(1.5f, () => Core.Time.SetTimeScale(1f), useUnscaledTime: true);

// 7. Scene Director, Assets & Web / Cloudflare R2
Core.Scene.SetDefaultTransition(myLoadingCurtain);                      // Cắm ISceneTransition (Fade / Loading Screen)
await Core.Scene.LoadSingleAsync("BattleScene", minDuration: 0.8f);     // Chống bấm chồng (IsLoading) + giữ đủ 0.8s!
await Core.Scene.ReloadCurrentAsync(minDuration: 0.5f);                 // Chơi lại màn hiện tại 1 dòng!
await Core.Assets.UpdateCatalogsAsync();                                // Hot-update Addressables catalog từ Cloudflare R2
using var assetScope = Core.Assets.CreateScope();                       // Tự xả toàn bộ asset + ảnh Web khi ra khỏi scope!
var boss = await assetScope.InstantiateAsync<Enemy>("boss_prefab", pos, Quaternion.identity);
var cfg = await Core.Web.GetJsonAsync<LiveCfg>("https://cdn.game.com/cfg.json", WebRequestOptions.Cached(600));
var banner = await Core.Web.LoadSpriteAsync("https://cdn.game.com/banner.png", assetScope, WebRequestOptions.Cached(86400));

// 8. Lấy Service riêng, ConfigRepository (JSON/SO), Log phân màu, hoặc tạo FSM State
var inv = Core.Get<MyInventoryService>();
fsm.AddState(Core.Create<MyBattleState>());
var weapons = new ConfigRepository<string, WeaponConfig>();
weapons.LoadFromJson(jsonText); // Hoặc truyền trực tiếp từ ScriptableObject List!
Core.Log.Info("Match started!", "Combat"); // Tự tô màu tag [Combat] trong Editor, tự hạ Warning ở Release!
```

---

## 3. Ba quy tắc vàng (nhớ là code không bao giờ rối)
1. **Popup đơn giản**: chỉ cần 1 file `MyPopup : UIViewBase<MyModel>`, gọi thẳng `Core.*` — **không cần tạo Presenter**. Chỉ tách `UIPresenterBase<TView, TModel>` cho màn hình phức tạp cần Unit Test riêng.
2. **Sự kiện xảy ra 1 lần** (*bắn súng, quái chết, thắng màn*) → `Core.Events.Publish(new ...)`. **Trạng thái hiển thị liên tục** (*HP, Vàng, Level*) → `ReactiveValue<T>`.
3. **1 `MonoBehaviour` = 1 file `.cs` trùng tên** (để Unity serialize Prefab không bị Missing Script) và **không dùng `??` trên `UnityEngine.Object`** (`if (x == null)`).
