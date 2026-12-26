# Hệ sinh thái GameCore: package nào làm gì, cài thế nào

[English](PACKAGES.md) · **Tiếng Việt**

GameCore gồm **một framework lõi** và các **package đi kèm**, mỗi package một repo riêng. Chỉ cài cái game cần.

| Package | Làm gì | Cần GameCoreFramework? | Unity tối thiểu | Phiên bản |
|---|---|---|---|---|
| [GameCoreFramework](https://github.com/O-S-K/GameCoreFramework) `com.gamecore.framework` | Lõi: DI container, boot, UI, Audio, Storage (save mã hoá), Pool, Scene, Assets, Data Tables (CSV/Sheet, A/B), Web, Events, Time, Performance, GameCore Hub | — | 2022.3 | 0.9.0 |
| [GameCoreDebug](https://github.com/O-S-K/GameCoreDebug) `com.gamecore.debug` | Debug overlay trong game (FPS/RAM, console, cheat `[DebugCommand]`, xem service lúc chạy) + Debug Filter cho Console của Editor | Bắt buộc | 6000.0 | 1.0.0 |
| [GameCoreSecurity](https://github.com/O-S-K/GameCoreSecurity) `com.gamecore.security` | Chống sửa bộ nhớ (`ProtectedInt/Float/Long`), mã hoá Addressables bundle, kiểm tra toàn vẹn gói, wizard build Release với Obfuz | Bắt buộc | 2022.3 | 1.0.0 |
| [GameCoreUIAnimation](https://github.com/O-S-K/GameCoreUIAnimation) `com.gamecore.uianimation` | Animation UI không GC: timeline, spring, preset, xem trước trong Edit Mode, button juice; tự làm transition cho UI của GameCore | Bắt buộc | 6000.0 | 2.1.0 |
| [GameCoreUIParticle](https://github.com/O-S-K/GameCoreUIParticle) `com.gamecore.uiparticle` | Particle vẽ bằng uGUI (không cần camera/canvas phụ), 12 kiểu xu bay về ví, số chạy, "+N", style asset | Không (tự nối khi có) | 2022.3 | 0.4.0 |
| [GameCoreTutorial](https://github.com/O-S-K/GameCoreTutorial) `com.gamecore.tutorial` | Tutorial: lớp tối khoét lỗ, bàn tay/mũi tên/kéo/vuốt, khung thoại, chuỗi bước bằng asset, checkpoint, trigger, chống kẹt | Không (tự nối khi có) | 2022.3 | 0.2.0 |
| [GameCoreInput](https://github.com/O-S-K/GameCoreInput) `com.gamecore.input` | Cảm ứng, bàn phím/chuột và tay cầm (Xbox, PlayStation, Switch): nhận diện thiết bị, focus cho menu, tên nút, đổi phím, rung | Bắt buộc | 2022.3 | 0.1.0 |
| [GameCorePlatform](https://github.com/O-S-K/GameCorePlatform) `com.gamecore.platform` | Thành tựu, bảng xếp hạng, cloud save, overlay: Steam (qua Steamworks.NET), Google Play Games (qua plugin của Google), Game Center, chỗ khác chạy local | Bắt buộc | 2022.3 | 0.1.0 |
| [GameCoreDemos](https://github.com/O-S-K/GameCoreDemos) | Project mẫu: FPS Arena, Survivor.io, Match-3, Quests (dùng tất cả package trên) | — | 6000.3 | — |

Tất cả đã được kiểm trên **Unity 6000.3**. Các package ghi tối thiểu 2022.3 chưa được chạy thử trên 2022.3.

## Cài đặt

Thêm vào `Packages/manifest.json`, chỉ giữ các dòng cần dùng:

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

- **UniTask phải cài riêng** và có trước framework, nếu không các assembly `GameCore.*` báo lỗi biên dịch.
- **Security** kéo theo Addressables (`com.unity.addressables` 2.0+). Obfuz là tuỳ chọn, cài bằng nút trong wizard.
- **UIParticle** và **Tutorial** dùng được cả trong project không có GameCore: bỏ hai dòng UniTask + framework là xong.
- **Khoá phiên bản:** thêm `#v<phiên bản>` (cột *Phiên bản* ở bảng trên) vào cuối URL, ví dụ
  `https://github.com/O-S-K/GameCoreTutorial.git#v0.2.0`. Cần một commit cụ thể thì dùng `#<commit>`. Không thêm gì là lấy
  `main` mới nhất. Package Manager cũng ghi commit đang dùng vào `packages-lock.json`.
- **Cập nhật bản mới:** nếu đã khoá theo tag thì đổi tag trong URL; nếu bám theo `main` thì bấm Update trong Package Manager,
  hoặc xoá mục của package đó trong `Packages/packages-lock.json`.
- **Đang sửa package trên máy:** thay URL bằng `file:` tới thư mục clone, ví dụ `"file:E:/UnityProjects/GameCoreTutorial"`.

## Chọn package theo nhu cầu

| Game cần | Cài |
|---|---|
| Khung game bất kỳ (boot, UI, save, audio, pool, scene) | framework + UniTask |
| Debug trên máy thật, cheat cho QA | + Debug |
| Chống hack bộ nhớ, bảo vệ asset trước khi lên store | + Security |
| Popup/màn hình có chuyển động đẹp | + UIAnimation |
| Phần thưởng có xu bay, hiệu ứng UI | + UIParticle |
| Hướng dẫn người chơi mới | + Tutorial |
| PC, tay cầm, đổi phím | + Input |
| Phát hành trên Steam | + Platform |

## Các package nối với nhau thế nào

Không package nào bắt buộc package khác ngoài framework. Khi có mặt cùng nhau, chúng tự nối (qua `versionDefines` trong asmdef):

| Khi có | Thì |
|---|---|
| UIParticle + framework | `Core.Get<IUIParticleFx>()`, âm thanh khi xu tới qua `IAudioService`, sự kiện trên `IEventBus`, trang Hub *Packages › UI Particle* |
| Tutorial + framework | `Core.Get<ITutorialService>()`, tiến độ tutorial lưu qua `IStorageService`, sự kiện `TutorialStepStartedEvent` / `TutorialEndedEvent`, trang Hub *Packages › Tutorial* |
| UIAnimation + framework | Transition của `IUIService` dùng animation của UIAnimation |
| Security + framework | Có thể lấy khoá mã hoá save từ Security: `new StorageModuleInstaller(GameCoreRoot.RuntimeSaveKeyProvider?.Invoke())` (xem Demo 3) |
| UIParticle + Tutorial | Tutorial chỉ vào nút nhận thưởng, xu bay về ví khi người chơi bấm (xem Demo 4) |

## Trang settings trên Hub

Mở **GameCore › Dashboard (Hub)** (Ctrl+Alt+G):

- **Nhóm PACKAGES:** trang settings của từng package đã cài (UI Particle, Tutorial…).
- **Nhóm GAME:** trang settings của chính game. Gắn `[GameCoreSettings("Game/<Trang>")]` lên ScriptableObject là trang tự hiện (ví dụ *GAME › Quest* trong Demo 4).
- **Overview & Setup:** liệt kê các package GameCore đang cài và phiên bản.

## Tài liệu từng package

Mỗi repo có `README.md` (cách dùng) và `SKILL.md` (ghi chú ngắn cho người và cho AI khi viết code). Sample nằm trong
Package Manager › tên package › **Samples**.

| Package | Bắt đầu đọc từ |
|---|---|
| Framework | [README](README.vi.md), [CHEATSHEET](CHEATSHEET.vi.md), [CHANGELOG](CHANGELOG.md), sample *Quick Start (10 minutes)* |
| Debug | README › Highlights; menu *GameCore › Debug* |
| Security | README › Features; menu *GameCore › Security › Setup & Build Wizard (1-Click)* |
| UIAnimation | README; menu *GameCore › UI Animation › Open Timeline Studio Window* |
| UIParticle | README › Coin flight styles; sample *Demo* (Coin Lab) |
| Input | README › Quick start |
| Platform | README › Use, Cloud saves |
| Tutorial | README › Quick start, Real-game situations; sample *Demo* (`TutorialDemo.unity`) |
