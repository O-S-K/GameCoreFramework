# GameCore Modular Framework

[English](README.md) · **Tiếng Việt**

Gọn nhẹ, dễ dùng ngay sau 1 phút (`Core.*` + `GameCoreRoot` + `container.Register<T>()`), đồng thời đủ sạch & mạnh để mở rộng cho **game lớn, nhiều dự án Unity (2022.3 / Unity 6+)**.

👉 **Bắt đầu ngay trong 1 phút**: xem [CHEATSHEET.vi.md](CHEATSHEET.vi.md) · **Hướng dẫn cho AI Agent**: xem [SKILL.md](SKILL.md) · **Các package đi kèm (Debug, Security, UI Animation, UI Particle, Tutorial)**: xem [PACKAGES.vi.md](PACKAGES.vi.md)

## Requirements
- Unity `2022.3+` / `Unity 6`
- `UniTask` (`com.cysharp.unitask`) — **bắt buộc, phải cài riêng** (xem "Cài đặt" bên dưới), `Newtonsoft.Json` (tự cài theo package).
- *(Tùy chọn)* `Addressables` (`com.unity.addressables` ≥ 1.19): có cài thì tự bật `GAMECORE_ADDRESSABLES`; không cài thì dùng `ResourcesAssetProvider` + `UnitySceneLoader`.
- *(Tùy chọn)* `DOTween` (thêm Define `GAMECORE_DOTWEEN`), `Burst` (tự bật `GAMECORE_BURST_ENABLED`).
- **0 phụ thuộc Odin Inspector**.

## Cài đặt
Thêm vào `Packages/manifest.json` của project (UniTask phải có trước, nếu không các assembly `GameCore.*` sẽ báo lỗi biên dịch):

```json
{
  "dependencies": {
    "com.cysharp.unitask": "https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask",
    "com.gamecore.framework": "https://github.com/O-S-K/GameCoreFramework.git"
  }
}
```

Muốn cố định phiên bản thay vì bám theo `main`: thêm tag vào cuối URL, ví dụ `https://github.com/O-S-K/GameCoreFramework.git#v0.9.0`. Lịch sử thay đổi: [CHANGELOG.md](CHANGELOG.md). Cài thêm package đi kèm: [PACKAGES.vi.md](PACKAGES.vi.md).

**Build IL2CPP:** class đăng ký bằng `container.Register<T>()` / `Core.Create<T>()` cần `[Preserve]` trên constructor khi Managed Stripping ở mức Medium/High — xem [Docs~/IL2CPP.md](Docs~/IL2CPP.md).

## Bắt đầu nhanh (10 phút)

Import sample **Quick Start** (Package Manager > GameCore Modular Framework > Samples), tạo scene trống, thêm một GameObject
gắn `QuickStartBootstrapper`, rồi bấm Play. Toàn bộ phần thiết lập nằm trong một file:

```csharp
public sealed class QuickStartBootstrapper : AppBootstrapper
{
    protected override void ConfigureRoot(ServiceContainer container)
    {
        container.Install(new StorageModuleInstaller()); // thêm Core.Storage
        container.Register<CoinService>();               // tự inject constructor, tự tick nếu là ITickable
    }

    protected override async UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)
    {
        var save = await Core.Storage.LoadAsync("quickstart", new QuickStartSave(), ct: ct);
        Core.Get<CoinService>().SetCoins(save.Coins);
        Core.Events.Subscribe<CoinsChanged>(e => Debug.Log($"Coins: {e.Total}"));
    }
}
```

Giải thích từng bước nằm trong `Samples~/QuickStart/README.md`. Ba demo (FPS Arena, Survivor.io, Match-3) cho thấy cách dùng Pool, UI, Audio và Scene trong một game hoàn chỉnh.

## Công cụ Editor

Mở `GameCore > Dashboard (Hub)` (Ctrl+Alt+G). Mỗi công cụ cũng mở được thành cửa sổ riêng từ menu `GameCore > <Module> > ... (Window)`.

| Công cụ | Dùng để |
|---|---|
| Setup & Generators | Checklist scene kèm nút sửa một chạm, tạo và gán catalog, sinh Bootstrapper / Save data / Service, cài package đi kèm. |
| Storage (Save Data) | Xem save nằm ở đâu, đọc và sửa save (tự giải mã + giải nén), Format / Validate / Find, khôi phục `.bak`, xoá save và PlayerPrefs. |
| Audio | Quản lý mọi `AudioLibrarySO`: sửa từng entry, nghe thử trong Editor, thêm clip hàng loạt, gán mixer, mixer live khi chạy game, sinh hằng số id. |
| Audio Editor | Chỉnh từng clip của một sound ngay trên sóng âm: cắt đầu/cuối, fade, delay, pan, pitch, effect, automation, cách chọn clip tiếp theo. Không đụng file gốc; "Save as .wav" xuất ra file mới. |
| Pools | Theo dõi live từng pool (đang dùng / tổng / đỉnh / bộ nhớ), gợi ý prewarm, sửa `PoolCatalogSO`. |
| UI Views | Quản lý `UICatalogSO`, mở/đóng view khi chạy game, tạo View + Presenter + prefab trong một bước. |
| Events | Đếm và log event khi chạy game, xem ai đang subscribe, publish thử, sinh struct event mới. |

### Trang settings của game (`[GameCoreSettings]`)

Không cần viết code Editor cho bảng settings/data của game: gắn attribute lên ScriptableObject, Hub tự dựng trang.

```csharp
[GameCoreSettings("Game/Quest", Order = 10, DefaultAssetPath = "Assets/_Game/Data/Quest/QuestCardSettings.asset")]
public sealed class QuestCardSettings : ScriptableObject { ... }
```

- Mọi class cùng đường dẫn (`"Game/Quest"`) nằm chung một trang; mỗi asset là một thẻ có inspector nhúng, đường dẫn, Ping / Select.
- Phần đầu đường dẫn chọn nhóm ở thanh bên (Game, Core, UI, Packages…); không ghi nhóm thì class trong `Assets/` vào GAME, class trong package vào PACKAGES.
- Class chưa có asset hiện thẻ "Create". Ô tìm kiếm của trang tìm cả theo tên field.
- Chuột phải một trang ở thanh bên (hoặc nút "Pin to top") để ghim lên nhóm PINNED; bấm tiêu đề nhóm để thu gọn.
- Như mọi ScriptableObject, class phải nằm trong file `.cs` cùng tên.

Code thuộc về game vẫn nằm trong game: GameCore chỉ cung cấp attribute và trang vẽ chung. Package khác có thể thêm trang riêng qua `IGameCoreDashboardTabProvider`.

Save mã hoá: nhập passphrase, bấm **From scene**, hoặc vào Play Mode để công cụ dùng luôn key của game đang chạy.
Passphrase chỉ được giữ trong phiên Editor hiện tại, không ghi ra đĩa.

## 4 Assemblies gọn gàng
1. `GameCore.Core` — Facade `Core.*`, Scoped `ServiceContainer` (hỗ trợ 1-line `Register<T>()`), `TickRunner` (Scaled + Unscaled), `TimeService`, `EventBus` (struct 0-GC + sticky), `ReactiveValue`/`ReactiveList`, `AsyncStateMachine`, `AsyncBootPipeline`, `LogService`, và toàn bộ Interfaces (`GameCore.Abstractions`).
2. `GameCore.Modules` — `GameCoreRoot` (1 Inspector duy nhất bật/tắt 6 module), `Assets` (Addressables RefCount + Single-Flight + `AssetScope`), `Pooling` (`RecycleOldest` + Spread Prewarm + Groups), `Storage` (Json/Xml/Raw × Persistent/Cache/Custom/PlayerPrefs/WebGL × GZip × AES-256 + HMAC (khóa dẫn xuất PBKDF2) × Backup + `AutoSaveService`), `Scene` (Single+Additive + Addressables), `UI` (`UIRoot` chuẩn 0/1 + iPad, MVP `UIPresenterBase`, Priority Popup Queue, `GoBackAsync`, `VirtualScrollView`), `Audio` (BGM Cross-fade, Cooldown/Polyphony, 3D Spatial, AudioMixer).
3. `GameCore.UI.DOTween` — Adapter DOTween tùy chọn.
4. `GameCore.Editor` — **`GameCore → Quick Setup Scene`** (1-Click) + **`GameCore → Runtime Inspector & Setup`**.

## License
[MIT](LICENSE.md)
