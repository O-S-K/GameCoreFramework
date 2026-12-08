# GameCore Modular Framework

Gọn nhẹ, dễ dùng ngay sau 1 phút (`Core.*` + `GameCoreRoot` + `container.Register<T>()`), đồng thời đủ sạch & mạnh để mở rộng cho **game lớn, nhiều dự án Unity (2022.3 / Unity 6+)**.

👉 **Bắt đầu ngay trong 1 phút**: xem [CHEATSHEET.md](CHEATSHEET.md) · **Hướng dẫn cho AI Agent**: xem [SKILL.md](SKILL.md)

## Requirements
- Unity `2022.3+` / `Unity 6`
- `UniTask` (`com.cysharp.unitask`), `Addressables`, `Newtonsoft.Json`
- *(Tùy chọn)* `DOTween` (thêm Define `GAMECORE_DOTWEEN`)
- **0 phụ thuộc Odin Inspector**.

## 4 Assemblies gọn gàng
1. `GameCore.Core` — Facade `Core.*`, Scoped `ServiceContainer` (hỗ trợ 1-line `Register<T>()`), `TickRunner` (Scaled + Unscaled), `TimeService`, `EventBus` (struct 0-GC + sticky), `ReactiveValue`/`ReactiveList`, `AsyncStateMachine`, `AsyncBootPipeline`, `LogService`, và toàn bộ Interfaces (`GameCore.Abstractions`).
2. `GameCore.Modules` — `GameCoreRoot` (1 Inspector duy nhất bật/tắt 6 module), `Assets` (Addressables RefCount + Single-Flight + `AssetScope`), `Pooling` (`RecycleOldest` + Spread Prewarm + Groups), `Storage` (Json/Xml/Raw × Persistent/Cache/Custom/PlayerPrefs/WebGL × GZip × AES-256 × Backup + `AutoSaveService`), `Scene` (Single+Additive + Addressables), `UI` (`UIRoot` chuẩn 0/1 + iPad, MVP `UIPresenterBase`, Priority Popup Queue, `GoBackAsync`, `VirtualScrollView`), `Audio` (BGM Cross-fade, Cooldown/Polyphony, 3D Spatial, AudioMixer).
3. `GameCore.UI.DOTween` — Adapter DOTween tùy chọn.
4. `GameCore.Editor` — **`GameCore → Quick Setup Scene`** (1-Click) + **`GameCore → Runtime Inspector & Setup`**.
