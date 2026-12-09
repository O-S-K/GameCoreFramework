---
name: gamecore-ui-screen
description: Build a GameCore UI screen or popup from a design spec or Figma frame into MVP View/Presenter + UIAnimator + UIButtonJuice + Prefab exclusively through Unity MCP.
---

# GameCore UI Screen & Prefab Builder

Use this skill whenever creating or modifying a UI screen, HUD, or popup.

## Hard Rules
1. **NEVER hand-edit `.prefab` or `.unity` YAML** when Unity MCP is available. Always construct and validate prefabs inside the running Unity Editor via Unity MCP.
2. **Strict CanvasScaler Rule:** `matchWidthOrHeight` is strictly `0` (portrait width) or `1` (landscape height) with iPad handling via `UIRoot`. Never `0.5`.
3. **MVP Pattern:**
   - `<Name>View.cs : UIViewBase` — serialized UI references + pure display/event methods.
   - `<Name>Presenter.cs` — state, `Core.Events` subscriptions, `Core.Audio` / `Core.UI` calls, clean `Dispose()`.
   - `<Name>Model.cs` (optional) — pure data/reactive state.

## Workflow
1. **Gather Layout & Assets:**
   - If Figma MCP is connected, inspect the target frame layout, typography, spacing, and export required sprites into `Assets/Art/UI/<Feature>/`.
   - Confirm target UI Layer (`HUD`, `Popup`, `Overlay`, `Toast`) and caching policy (`HideAndCache` vs `DestroyOnHide`).
2. **Write MVP Scripts First:**
   - Create `View`, `Presenter`, and `Model` in the feature's runtime assembly.
   - If the screen displays >15 items, bind a `VirtualScrollView<TModel, TItemView>`.
   - Trigger `refresh_unity` and confirm 0 compile errors.
3. **Assemble Prefab via Unity MCP:**
   - Build clean RectTransform hierarchy (`Backdrop` → `Panel` → `Header / Body / Footer`).
   - Attach `<Name>View`, bind all serialized fields, and verify 0 missing references.
   - Attach `UIAnimator` (with Show + Hide clips using only `Transform` / `CanvasGroup` tracks so 0 Layout-Rebuild warnings).
   - Attach `UIButtonJuice` to every interactive button.
   - Save prefab as `PF_<Feature>_<Name>.prefab` and register it in `UICatalogSO`.
4. **Audit & Verify Live:**
   - Run `UIAnimationMenuItems.AuditScenePerformance()` → **0 Layout-Rebuild warnings**.
   - Test Open → Close → Open cycle in PlayMode to confirm `HideAndCache` has zero scale/position drift.
