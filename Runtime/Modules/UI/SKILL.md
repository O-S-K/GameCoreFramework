---
name: gamecore-ui
description: How to build Multi-Canvas UI with MVP Presenters (UIPresenterBase), UICatalogSO, Priority Popup Queue, GoBackAsync, ViewClosePolicy, optional DOTween transitions, and VirtualScrollView.
---

# GameCore.UI Skill

## Setup
```csharp
// Use GameCoreRoot in Scene (Menu: GameCore -> Quick Setup Scene), or install manually:
container.Install(new UIModuleInstaller(uiCatalogSO, UIRootConfig.PortraitOverlay));
// 1-line auto-wired Presenter binding:
Core.UI.BindPresenter<ShopView, ShopPresenter>();
```

## Architecture: MVP + Reactive State + Strict 0/1 Adaptive UIRoot
- **UIRoot**: 6 isolated canvases (`Background`, `Screen`, `Popup`, `Toast`, `Overlay`, `Blocker`). CanvasScaler strictly uses `0` (Width) or `1` (Height) with automatic iPad/Tablet 4:3 detection — NEVER `0.5`.
- **Simple Popups**: Inherit `UIViewBase<TModel>` directly. Optionally tick `Use Backdrop` + `Close On Backdrop Click` in the Inspector for an automatic dimmed backdrop.
- **Complex Screens/Popups**:
  - `MyView : UIViewBase` — Dumb MonoBehaviour holding UI refs, exposing `Render(...)` methods and C# `event Action`.
  - `MyPresenter : UIPresenterBase<MyView, MyModel>` — Pure C# receiving services via constructor. Automatically receives `ViewToken`, `Subscriptions` (`SubscriptionBag`), and `Assets` (`IAssetScope`) — all auto-disposed on close and automatically re-attached on `GoBackAsync`!

## Core Operations
- `Core.UI.Open<ShopView>(model)` / `await Core.UI.OpenAsync<ShopView>(model, options, ct)` — multi-waiter in-flight lock (safe against same-frame double-click spam).
- `await Core.UI.PreloadAsync<ShopView>(ct)` — pre-instantiate heavy views during loading screens.
- `Core.UI.Get<ShopView>()` / `Core.UI.TryGet<ShopView>(out var view)` — fetch active/cached view directly.
- `await Core.UI.EnqueueAsync<RewardPopup>(reward, priority: 100)` + `Core.UI.ClearPopupQueue()` + `Core.UI.PendingPopupCount`.
- `Core.UI.Close<ShopView>()` / `Core.UI.CloseTop()` / `await Core.UI.CloseAllAsync(UILayer.Popup)`.
- `await Core.UI.GoBackAsync(ct)` — checks `IBackHandler` -> closes top Popup -> restores previous Screen with its Presenter & LastModel.
- **`ViewClosePolicy`**:
  - `HideAndCache`: `SetActive(false)` for regular reuse.
  - `CanvasToggle`: toggles `Canvas.enabled` + `GraphicRaycaster.enabled` (0ms reopen, avoids LayoutRebuild spikes!).
  - `DestroyAndRelease`: destroys instance and releases Addressables + `AssetScope` RAM.

## VirtualScrollView (`VirtualScrollView<TModel, TItemView>`)
- Inherit `VirtualScrollView<MyData, MyItemView>` and implement `IVirtualScrollItem<MyData>` on the item prefab.
- Do NOT put `LayoutGroup` or `ContentSizeFitter` on the ScrollRect Content.
- Supports Vertical/Horizontal, Grid (`_crossAxisCount > 1`), Snap, Infinite Loop, `JumpToIndexAsync`, and `Bind(ReactiveList<T>)`.

## Keyboard / Gamepad Focus
- Needs no view code: with `com.gamecore.input`, the top popup or screen gets and traps the focus. Set **Default Focus** on the view (or override
  `DefaultFocus`) for a better first button. Without it, the first usable `Selectable` is taken.
- Do not call `EventSystem.SetSelectedGameObject` when opening views, and do not add a focus trap of your own.
- Buttons with navigation `None` are never focused automatically (use it for close-on-background areas).
- Views outside the UI root (tutorial, debug) keep the selection they set.

## Optional DOTween Adapter
Add Scripting Define Symbol `GAMECORE_DOTWEEN` and register `new DOTweenPopupTransition()` as `IUITransition`.
