# GameCore Modular Framework

Gọn nhẹ, dễ dùng ngay sau 1 phút (`Core.*` + `GameCoreRoot` + `container.Register<T>()`), đồng thời đủ sạch & mạnh để mở rộng cho **game lớn, nhiều dự án Unity (2022.3 / Unity 6+)**.

👉 **Bắt đầu ngay trong 1 phút**: xem [CHEATSHEET.md](CHEATSHEET.md) · **Hướng dẫn cho AI Agent**: xem [SKILL.md](SKILL.md)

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

Nên khóa phiên bản bằng tag (`...GameCoreFramework.git#v0.9.0`) thay vì bám theo `main`. Lịch sử thay đổi: [CHANGELOG.md](CHANGELOG.md).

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

Mở `GameCore > Dashboard (Hub)` (Ctrl+Shift+G). Mỗi module có một tab:

| Tab | Dùng để |
|---|---|
| Storage (Save Data) | Xem save nằm ở thư mục nào, mở thư mục, đọc và sửa file save (tự giải mã + giải nén), xoá save, xoá PlayerPrefs. Không cần vào Play Mode. |
| Audio | Duyệt `AudioLibrarySO`, nghe thử clip ngay trong Editor, thêm nhanh clip đang chọn, chỉnh volume/mute khi đang chạy game. |
| Pools | Xem số instance đang dùng / tổng / đỉnh của từng pool khi đang chạy, kiểm tra `PoolCatalogSO`. |
| UI Views | Mở/đóng view khi đang chạy, kiểm tra `UICatalogSO`, tạo cặp script `<Tên>View` + `<Tên>Presenter`. |
| Events | Đếm số lần mỗi event được publish khi đang chạy, liệt kê mọi struct `IEvent` trong project. |

Save mã hoá cần passphrase: bấm **From scene** để lấy key đang gõ trong `GameCoreRoot`, hoặc nhập key mà `ISaveKeyProvider` của game trả về.
Passphrase chỉ được giữ trong phiên Editor hiện tại, không ghi ra đĩa.

## 4 Assemblies gọn gàng
1. `GameCore.Core` — Facade `Core.*`, Scoped `ServiceContainer` (hỗ trợ 1-line `Register<T>()`), `TickRunner` (Scaled + Unscaled), `TimeService`, `EventBus` (struct 0-GC + sticky), `ReactiveValue`/`ReactiveList`, `AsyncStateMachine`, `AsyncBootPipeline`, `LogService`, và toàn bộ Interfaces (`GameCore.Abstractions`).
2. `GameCore.Modules` — `GameCoreRoot` (1 Inspector duy nhất bật/tắt 6 module), `Assets` (Addressables RefCount + Single-Flight + `AssetScope`), `Pooling` (`RecycleOldest` + Spread Prewarm + Groups), `Storage` (Json/Xml/Raw × Persistent/Cache/Custom/PlayerPrefs/WebGL × GZip × AES-256 + HMAC (khóa dẫn xuất PBKDF2) × Backup + `AutoSaveService`), `Scene` (Single+Additive + Addressables), `UI` (`UIRoot` chuẩn 0/1 + iPad, MVP `UIPresenterBase`, Priority Popup Queue, `GoBackAsync`, `VirtualScrollView`), `Audio` (BGM Cross-fade, Cooldown/Polyphony, 3D Spatial, AudioMixer).
3. `GameCore.UI.DOTween` — Adapter DOTween tùy chọn.
4. `GameCore.Editor` — **`GameCore → Quick Setup Scene`** (1-Click) + **`GameCore → Runtime Inspector & Setup`**.

## License
[MIT](LICENSE.md)
