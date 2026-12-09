# GameCore Engineering Conventions

## 1. Zero-GC & Mobile Performance Rules
- **NO LINQ** (`Select`, `Where`, `ToList`, `Any`, `Count()`) in per-frame ticks, input handlers, collision loops, or pool spawn/despawn.
- **NO `MonoBehaviour.Update / FixedUpdate / LateUpdate`** in feature scripts — inherit `ManagedBehaviour`, implement `ITickable`, or use `JobTransformBehaviour`.
- **Cache everything:** `Shader.PropertyToID`, `WaitForSeconds` (prefer `UniTask.Delay`), `MaterialPropertyBlock`, reusable `List<T>` query buffers (`table.FillWhere(pred, _buffer)`).
- **Use blittable structs** (`byte` instead of `bool`) inside Unity C# Jobs (`NativeArray<T>`).
- **Protect sensitive runtime values** (currency, HP, score) with `ProtectedInt` / `ProtectedFloat` / `ProtectedLong` (0-GC union-backed) when `com.gamecore.security` is installed.

## 2. UI & CanvasScaler Rules
- **Strict CanvasScaler Rule:** `matchWidthOrHeight` MUST be strictly **`0` (Width)** or **`1` (Height)** with iPad/tablet aspect ratio detection (`UIRoot`). **NEVER use `0.5`**.
- **MVP Separation:**
  - `View : UIViewBase` owns serialized UI references and pure visual rendering only — no business logic.
  - `Presenter` owns state, subscribes to `Core.Events`, calls services, and pushes state into View.
- **UI Animations:**
  - Attach `UIAnimator` for Show/Hide timelines (auto-wired into `IUIService` via `GameCoreRoot.RuntimeUITransitionDecorator`) and `UIButtonJuice` on interactive buttons.
  - Animate `Transform` / `CanvasGroup` only — avoid animating `LayoutElement` / `RectTransform.sizeDelta` inside `LayoutGroup` (triggers expensive Canvas layout rebuilds; verify with `Audit Scene Performance`).
  - `HideAndCache` views must rely on `UIAnimator`'s pristine authored baseline to avoid scale/position drift across repeated open/close cycles.
- **Long Lists:** Always use `VirtualScrollView<TModel, TItemView>` for >15 items.

## 3. Data Tables (`DataTableSO<TKey, TRow>`)
- Define immutable/serialized row classes implementing `IDataRow<TKey>` (+ optional `IDataRowValidatable` for balance sanity checks).
- Map CSV / Google Sheets headers explicitly with `[DataColumn("ColumnName", Required = true)]`.
- Support A/B tests via optional `Variant` column (blank = base row, `"exp_b"` = variant override).
- Never mutate baked `DataTableSO` rows at runtime.

## 4. Naming & Folder Layout
- Feature folders organized by vertical slice: `Assets/Game/<Feature>/{Runtime,Editor,Tests,Prefabs,Configs}/`.
- Prefabs prefixed cleanly: `PF_<Feature>_<Name>.prefab` (e.g., `PF_Shop_Popup.prefab`).
- ScriptableObjects suffixed with `SO`: `EnemyTableSO.cs`, `PerformanceProfileSO.cs`.
- Interfaces prefixed with `I`: `IGameCoreDashboardTab`, `IPerformanceService`.

## 5. Testing & Verification Standards
- Pure C# logic, DataTable baking, Boot pipelines, and State Machines MUST have EditMode NUnit tests (`*.Tests.EditMode.asmdef`).
- Every UI/Scene/Prefab edit MUST be verified via Unity MCP (`refresh_unity` → `read_console` 0 errors/warnings → `run_tests`).
- Never suppress compiler warnings blindly; keep console at **0 errors, 0 warnings**.
