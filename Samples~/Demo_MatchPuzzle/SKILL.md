---
name: demo-match-puzzle
description: Reference implementation of a Match-3 Saga Puzzle game built on GameCoreFramework demonstrating pure-C# PuzzleBoardEngine, async Cascade FSM, VirtualScrollView 100-level Grid bound to ReactiveList, MVP Presenters, and multi-format Storage (Encrypted JSON + PlayerPrefs + XML export).
---

# Demo 3: Match-3 Puzzle (Saga 100 Levels)

## Cách chạy nhanh (0 setup prefab)
1. Import sample `Demo 3 - Match-3 Puzzle` từ Package Manager.
2. Tạo Scene trống → Tạo GameObject trống → Gắn `PuzzleDemoBootstrapper`.
3. Bấm **Play**:
   - Click lần lượt 2 ô liền kề để đổi chỗ tạo hàng/cột 3+ ô cùng màu/số (tự động Cascade Combo!).
   - Bấm **100 LEVELS (VirtualScrollView)** để cuộn mượt bảng chọn 100 màn (chỉ tạo ~20 button trong viewport).
   - Bấm **EXPORT LEVEL (XML)** để xuất cấu hình màn hiện tại ra file XML bằng `StorageFormat.Xml`.

## Core Features được khai thác tối đa
- **Pure C# `PuzzleBoardEngine`**: Tách biệt 100% khỏi Unity — có thể chạy hàng nghìn ván mô phỏng cân bằng màn chơi trong EditMode Test.
- **`AsyncStateMachine`**: `PuzzleInputState` → `PuzzleResolveState` (cascade combo bất đồng bộ + tăng pitch âm thanh theo chuỗi combo) → `PuzzleEndState`.
- **`VirtualScrollView` (4-column Grid) + `ReactiveList<LevelEntryModel>`**: Hiển thị 100 màn Saga mượt 60 FPS không dùng `LayoutGroup`.
- **MVP UI (`PuzzleBoardPresenter`, `PuzzleLevelSelectPresenter`, `PuzzleResultPopupPresenter`)** + **Priority Popup Queue**.
- **Multi-Format & Multi-Location `IStorageService`**: Tiến độ màn lưu Encrypted+Compressed JSON (`StorageOptions.Secure("Puzzle_Slot1")`) qua `IAutoSaveService`; cấu hình Audio lưu `PlayerPrefs`; xuất màn chơi dùng `StorageFormat.Xml` + `StorageLocation.CustomPath`.
