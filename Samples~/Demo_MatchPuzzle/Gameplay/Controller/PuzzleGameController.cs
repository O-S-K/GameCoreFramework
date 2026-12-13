using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.MatchPuzzle
{
    /// <summary>
    /// Controller coordinating PuzzleBoardEngine, 5-state AsyncStateMachine, Boosters,
    /// Audio, Encrypted+GZip AutoSave, XML Level Export/Import, and Multi-Canvas UI.
    /// </summary>
    public sealed class PuzzleGameController : IDisposable
    {
        public const string ProgressSaveKey = "puzzle_progress";
        public const string ProgressSubFolder = "Puzzle_Slot1";

        private readonly PuzzleBoardEngine _board;
        private readonly PuzzleSessionState _state;
        private readonly IConfigRepository<int, PuzzleLevelConfig> _levels;
        private readonly IStateMachine _fsm;
        private readonly IStorageService _storage;
        private readonly IAutoSaveService _autoSave;
        private readonly IUIService _ui;
        private readonly IAudioService _audio;
        private readonly IEventBus _bus;
        private readonly SubscriptionBag _subs = new();

        private CancellationTokenSource _levelCts;
        private int _autoMoveCounter;

        public event Action OnBoardVisualRefreshRequested;

        // Animation hooks wired by PuzzleBoardPresenter (fall back gracefully when headless)
        public Func<int, int, int, int, bool, CancellationToken, UniTask> AnimateSwapHandler;
        public Func<BoardStepResult, CancellationToken, UniTask> AnimatePopHandler;
        public Func<List<FallMoveInfo>, CancellationToken, UniTask> AnimateDropHandler;
        public Func<CancellationToken, UniTask> AnimateShuffleHandler;
        public Action<int, int, string, Color> SpawnComboBannerHandler;
        public Action OnComboEndedHandler;

        public CancellationToken LevelToken => _levelCts?.Token ?? CancellationToken.None;

        public PuzzleGameController(
            PuzzleBoardEngine board,
            PuzzleSessionState state,
            IConfigRepository<int, PuzzleLevelConfig> levels,
            IStateMachine fsm,
            IStorageService storage,
            IAutoSaveService autoSave,
            IUIService ui,
            IAudioService audio,
            IEventBus bus)
        {
            _board = board;
            _state = state;
            _levels = levels;
            _fsm = fsm;
            _storage = storage;
            _autoSave = autoSave;
            _ui = ui;
            _audio = audio;
            _bus = bus;

            _subs.Add(_bus.Subscribe<PuzzleTileSelectedEvent>(HandleTileSelected));
            _subs.Add(_bus.Subscribe<PuzzleSwipeRequestedEvent>(HandleSwipeRequested));
            _autoSave?.RegisterSource(ProgressSaveKey, () => _state.SaveData, StorageOptions.Secure(ProgressSubFolder, compress: true), defaultDebounceSeconds: 1.0f);
        }

        public UniTask StartLevelAsync(int levelId, CancellationToken ct = default)
        {
            var cfg = _levels.GetOrThrow(Mathf.Clamp(levelId, 1, _levels.Count));
            return StartConfigAsync(cfg, ct);
        }

        public async UniTask StartConfigAsync(PuzzleLevelConfig cfg, CancellationToken ct = default)
        {
            CancelLevelOperations();
            _levelCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = _levelCts.Token;

            _state.ActiveConfig = cfg;
            _state.EndlessMode.Value = false;
            _state.CurrentLevel.Value = cfg.Id;
            _state.ChapterName.Value = string.IsNullOrEmpty(cfg.ChapterName) ? "Custom XML" : cfg.ChapterName;
            _state.Score.Value = 0;
            _state.TargetScore.Value = Mathf.Max(100, cfg.TargetScore);
            _state.Star2Score.Value = cfg.Star2Score > cfg.TargetScore ? cfg.Star2Score : Mathf.RoundToInt(cfg.TargetScore * 1.45f);
            _state.Star3Score.Value = cfg.Star3Score > _state.Star2Score.Value ? cfg.Star3Score : Mathf.RoundToInt(cfg.TargetScore * 2.0f);
            _state.MovesLeft.Value = Mathf.Clamp(cfg.MaxMoves, 5, 50);
            _state.Combo.Value = 0;
            _state.HammerModeActive.Value = false;
            _state.SelectedRow = -1;
            _state.SelectedCol = -1;
            _state.ClearHint();
            _state.SyncInventoryFromSave();

            _board.GenerateBoard(cfg.GridSize, cfg.ColorCount, cfg.IceCells);
            _state.IceTotal.Value = _board.IceRemaining;
            _state.IceRemaining.Value = _board.IceRemaining;

            _state.StatusMessage.Value = _board.IceRemaining > 0
                ? $"Lv.{cfg.Id} ({_state.ChapterName.Value}) — Score {cfg.TargetScore} & Clear {_board.IceRemaining} Ice!"
                : $"Lv.{cfg.Id} ({_state.ChapterName.Value}) — Reach {cfg.TargetScore} pts!";

            RebuildLevelCatalogReactiveList();
            NotifyBoardChanged();

            await _fsm.ChangeStateAsync<PuzzleInputState>(token);
        }

        // ===========================
        // ACTIVE BOOSTERS (Hammer / Shuffle / +5 Moves)
        // ===========================
        public void ToggleHammerBooster()
        {
            if (_state.InputLocked || _fsm.IsTransitioning || _fsm.CurrentState is not PuzzleInputState)
                return;

            if (_state.HammerModeActive.Value)
            {
                _state.HammerModeActive.Value = false;
                _state.StatusMessage.Value = "Hammer targeting cancelled.";
                PlayUiClick();
                return;
            }

            if (_state.SaveData.HammerCount <= 0)
            {
                _state.StatusMessage.Value = "No Hammers left! Earn more from Milestone Chests (every 5 levels).";
                _audio.Play("sfx_puz_invalid", AudioPlayOptions.DefaultSfx);
                return;
            }

            _state.SelectedRow = -1;
            _state.SelectedCol = -1;
            ClearHint();
            _state.HammerModeActive.Value = true;
            _state.StatusMessage.Value = "HAMMER READY: Tap any tile to smash it (and crack Ice)!";
            PlayUiClick();
            NotifyBoardChanged();
        }

        public void UseShuffleBooster()
        {
            if (_state.InputLocked || _fsm.IsTransitioning || _fsm.CurrentState is not PuzzleInputState)
                return;

            if (_state.SaveData.ShuffleCount <= 0)
            {
                _state.StatusMessage.Value = "No Shuffles left! Earn more from Milestone Chests.";
                _audio.Play("sfx_puz_invalid", AudioPlayOptions.DefaultSfx);
                return;
            }

            _state.SaveData.ShuffleCount--;
            _state.SyncInventoryFromSave();
            _state.HammerModeActive.Value = false;
            _state.SelectedRow = -1;
            _state.SelectedCol = -1;
            ClearHint();
            MarkProgressDirty();

            _state.StatusMessage.Value = "SHUFFLE BOOSTER! Remixing gems...";
            PlayUiClick();
            _fsm.ChangeStateAsync<PuzzleDeadlockShuffleState>(LevelToken).Forget();
        }

        public bool UseExtraMovesBooster(bool fromDefeatPopup = false)
        {
            if (!fromDefeatPopup && (_state.InputLocked || _fsm.IsTransitioning || _fsm.CurrentState is not PuzzleInputState))
                return false;

            if (_state.SaveData.ExtraMovesCount <= 0)
            {
                _state.StatusMessage.Value = "No +5 Moves boosters left!";
                _audio.Play("sfx_puz_invalid", AudioPlayOptions.DefaultSfx);
                return false;
            }

            _state.SaveData.ExtraMovesCount--;
            _state.SyncInventoryFromSave();
            _state.MovesLeft.Value += 5;
            MarkProgressDirty();

            _state.StatusMessage.Value = "+5 EXTRA MOVES ADDED! Keep matching!";
            _audio.Play("sfx_puz_special", AudioPlayOptions.DefaultSfx);
            SpawnComboBannerHandler?.Invoke(_board.Size / 2, _board.Size / 2, "+5 MOVES!", new Color(0.3f, 0.95f, 0.45f));

            if (fromDefeatPopup)
            {
                _ui.Close<PuzzleResultPopupView>();
                _fsm.ChangeStateAsync<PuzzleInputState>(LevelToken).Forget();
            }

            return true;
        }

        // ===========================
        // XML EXPORT & IMPORT (StorageFormat.Xml + CustomPath)
        // ===========================
        public string GetXmlExportDirectory() => Path.Combine(Application.persistentDataPath, "PuzzleExports");

        public bool ExportCurrentLevelAsXml()
        {
            var cfg = _state.ActiveConfig ?? _levels.GetOrThrow(_state.CurrentLevel.Value);
            string exportDir = GetXmlExportDirectory();
            var xmlOpt = StorageOptions.Custom(exportDir, StorageFormat.Xml, encrypt: false);
            bool ok = _storage.Save($"level_{cfg.Id}", cfg, xmlOpt);
            _state.StatusMessage.Value = ok
                ? $"Exported XML -> PuzzleExports/level_{cfg.Id}.xml"
                : "XML export failed!";
            PlayUiClick();
            return ok;
        }

        public bool ImportCustomLevelFromXml(string key = null)
        {
            string exportDir = GetXmlExportDirectory();
            var xmlOpt = StorageOptions.Custom(exportDir, StorageFormat.Xml, encrypt: false);

            string targetKey = key;
            if (string.IsNullOrEmpty(targetKey))
            {
                string currentKey = $"level_{_state.CurrentLevel.Value}";
                if (_storage.Exists(currentKey, xmlOpt))
                {
                    targetKey = currentKey;
                }
                else
                {
                    string[] keys = _storage.ListKeys(xmlOpt);
                    if (keys != null && keys.Length > 0)
                        targetKey = keys[0];
                }
            }

            if (string.IsNullOrEmpty(targetKey) || !_storage.Exists(targetKey, xmlOpt))
            {
                _state.StatusMessage.Value = "No exported XML level found. Click EXPORT XML first!";
                _audio.Play("sfx_puz_invalid", AudioPlayOptions.DefaultSfx);
                return false;
            }

            var loaded = _storage.Load<PuzzleLevelConfig>(targetKey, null, xmlOpt);
            if (!ValidateImportedConfig(loaded, out string error))
            {
                _state.StatusMessage.Value = $"XML Import rejected: {error}";
                _audio.Play("sfx_puz_invalid", AudioPlayOptions.DefaultSfx);
                return false;
            }

            _state.StatusMessage.Value = $"Imported XML '{targetKey}.xml' (Lv.{loaded.Id})!";
            PlayUiClick();
            StartConfigAsync(loaded, CancellationToken.None).Forget();
            return true;
        }

        public static bool ValidateImportedConfig(PuzzleLevelConfig cfg, out string error)
        {
            if (cfg == null) { error = "Null or malformed XML."; return false; }
            if (cfg.GridSize < 5 || cfg.GridSize > 8) { error = $"GridSize {cfg.GridSize} out of [5..8]."; return false; }
            if (cfg.ColorCount < 3 || cfg.ColorCount > 6) { error = $"ColorCount {cfg.ColorCount} out of [3..6]."; return false; }
            if (cfg.MaxMoves < 5 || cfg.MaxMoves > 50) { error = $"MaxMoves {cfg.MaxMoves} out of [5..50]."; return false; }
            if (cfg.TargetScore < 100) { error = $"TargetScore {cfg.TargetScore} must be >= 100."; return false; }
            error = null;
            return true;
        }

        // ===========================
        // PROGRESS, MILESTONES & RESET
        // ===========================
        public void NotifyBoardChanged() => OnBoardVisualRefreshRequested?.Invoke();

        public void ShowHint(int r1, int c1, int r2, int c2)
        {
            _state.HintActive = true;
            _state.HintR1 = r1;
            _state.HintC1 = c1;
            _state.HintR2 = r2;
            _state.HintC2 = c2;
            _bus.Publish(new PuzzleHintChangedEvent(true, r1, c1, r2, c2));
            NotifyBoardChanged();
        }

        public void ClearHint()
        {
            if (!_state.HintActive) return;
            _state.ClearHint();
            _bus.Publish(new PuzzleHintChangedEvent(false, -1, -1, -1, -1));
            NotifyBoardChanged();
        }

        public void RebuildLevelCatalogReactiveList()
        {
            var list = new LevelEntryModel[_levels.Count];
            var claimed = _state.SaveData.ClaimedMilestones;
            for (int i = 1; i <= _levels.Count; i++)
            {
                _state.SaveData.StarsByLevel.TryGetValue(i, out int stars);
                bool isMilestone = i % 5 == 0;
                list[i - 1] = new LevelEntryModel
                {
                    LevelId = i,
                    Stars = stars,
                    Unlocked = i <= _state.SaveData.HighestUnlockedLevel,
                    ChapterIndex = Mathf.Clamp((i - 1) / 20, 0, 4),
                    IsCurrent = i == _state.SaveData.HighestUnlockedLevel,
                    IsMilestone = isMilestone,
                    MilestoneClaimed = isMilestone && claimed != null && claimed.Contains(i),
                    OnSelect = levelId =>
                    {
                        PlayUiClick();
                        _ui.Close<PuzzleLevelSelectPopupView>();
                        StartLevelAsync(levelId).Forget();
                    }
                };
            }
            _state.LevelCatalogItems.ReplaceAll(list);
        }

        public int SaveWinProgress(int levelId, int stars)
        {
            if (_state.SaveData.StarsByLevel == null)
                _state.SaveData.StarsByLevel = new Dictionary<int, int>();

            bool firstClear = !_state.SaveData.StarsByLevel.TryGetValue(levelId, out int prev);
            if (firstClear || stars > prev)
                _state.SaveData.StarsByLevel[levelId] = stars;

            int coinsEarned = firstClear ? (50 + stars * 15) : Mathf.Max(10, (stars - prev) * 20);
            _state.SaveData.Coins += coinsEarned;

            if (levelId >= _state.SaveData.HighestUnlockedLevel && levelId < _levels.Count)
                _state.SaveData.HighestUnlockedLevel = levelId + 1;

            _state.SyncInventoryFromSave();
            MarkProgressDirty();
            RebuildLevelCatalogReactiveList();
            return coinsEarned;
        }

        public bool TryClaimMilestoneChest(int levelId, out PuzzleMilestonePopupModel chestModel)
        {
            chestModel = null;
            if (levelId <= 0 || levelId % 5 != 0) return false;
            if (_state.SaveData.ClaimedMilestones == null)
                _state.SaveData.ClaimedMilestones = new List<int>();
            if (_state.SaveData.ClaimedMilestones.Contains(levelId)) return false;

            _state.SaveData.ClaimedMilestones.Add(levelId);
            const int bonusCoins = 150;
            const int bonusHammers = 1;
            const int bonusShuffles = 1;
            const int bonusExtraMoves = 1;

            _state.SaveData.Coins += bonusCoins;
            _state.SaveData.HammerCount += bonusHammers;
            _state.SaveData.ShuffleCount += bonusShuffles;
            _state.SaveData.ExtraMovesCount += bonusExtraMoves;

            _state.SyncInventoryFromSave();
            MarkProgressDirty();
            RebuildLevelCatalogReactiveList();

            chestModel = new PuzzleMilestonePopupModel(levelId, bonusCoins, bonusHammers, bonusShuffles, bonusExtraMoves);
            return true;
        }

        public void ResetAllProgress()
        {
            _state.SaveData = new PuzzleProgressSaveData();
            _state.SyncInventoryFromSave();
            _storage.Delete(ProgressSaveKey, StorageOptions.Secure(ProgressSubFolder, compress: true));
            MarkProgressDirty();
            _autoSave.FlushAllImmediate();
            RebuildLevelCatalogReactiveList();
            _state.StatusMessage.Value = "Progress reset to Level 1!";
            StartLevelAsync(1).Forget();
        }

        public void MarkProgressDirty()
        {
            _autoSave.MarkDirty(ProgressSaveKey);
        }

        /// <summary>
        /// Toggles Free / Endless Sandbox Mode (no level limit, infinite moves, no Win/Lose popups, 8x8 high-combo 5-color board).
        /// </summary>
        public void ToggleEndlessMode()
        {
            PlayUiClick();
            if (_state.EndlessMode.Value)
            {
                _state.EndlessMode.Value = false;
                _state.AutoPlayActive.Value = false;
                StartLevelAsync(_state.CurrentLevel.Value).Forget();
                return;
            }

            StartEndlessModeAsync().Forget();
        }

        public async UniTask StartEndlessModeAsync(CancellationToken ct = default)
        {
            CancelLevelOperations();
            _levelCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = _levelCts.Token;

            _state.EndlessMode.Value = true;
            _state.ChapterName.Value = "ENDLESS SANDBOX (8x8)";
            _state.Score.Value = 0;
            _state.TargetScore.Value = 999999;
            _state.Star2Score.Value = 999999;
            _state.Star3Score.Value = 999999;
            _state.MovesLeft.Value = 999;
            _state.Combo.Value = 0;
            _state.HammerModeActive.Value = false;
            _state.SelectedRow = -1;
            _state.SelectedCol = -1;
            _state.ClearHint();
            _autoMoveCounter = 0;

            // 8x8 board with 5 colors and 0 ice -> frequent cascades, specials, and explosive chains!
            _board.GenerateBoard(8, 5, null);
            _state.IceTotal.Value = 0;
            _state.IceRemaining.Value = 0;
            _state.StatusMessage.Value = "FREE MODE ON — Infinite moves! Press AUTO PLAY or SPACE for Supernova!";

            NotifyBoardChanged();
            await _fsm.ChangeStateAsync<PuzzleInputState>(token);
        }

        public void ToggleAutoPlay()
        {
            PlayUiClick();
            bool next = !_state.AutoPlayActive.Value;
            _state.AutoPlayActive.Value = next;
            _state.HammerModeActive.Value = false;
            _autoMoveCounter = 0;
            _state.StatusMessage.Value = next
                ? (_state.EndlessMode.Value ? "AUTO PLAY ON (FREE MODE) — Continuous Fire & Lightning Combos!" : "AUTO PLAY ON — AI matching best combos!")
                : "AUTO PLAY OFF — Manual control.";
        }

        /// <summary>
        /// Executes the highest-scoring valid swap automatically; in Endless Mode triggers a full-board Supernova every 6th move!
        /// </summary>
        public bool ExecuteAutoPlayMove()
        {
            if (_state.InputLocked || _fsm.IsTransitioning || _fsm.CurrentState is not PuzzleInputState)
                return false;

            _autoMoveCounter++;
            if (_state.EndlessMode.Value && _autoMoveCounter % 6 == 0)
                return TriggerSupernovaBlast();

            if (_board.FindBestValidMove(out int r1, out int c1, out int r2, out int c2))
            {
                ClearHint();
                _state.SelectedRow = -1;
                _state.SelectedCol = -1;
                _fsm.ChangeStateAsync<PuzzleResolveState, SwapRequestPayload>(
                    new SwapRequestPayload(r1, c1, r2, c2), LevelToken).Forget();
                return true;
            }

            _fsm.ChangeStateAsync<PuzzleDeadlockShuffleState>(LevelToken).Forget();
            return true;
        }

        /// <summary>
        /// Triggers an instant Supernova Board Blast (full-board lightning + fireballs + plasma lasers + cascade).
        /// Available during input state via Spacebar, NOVA BLAST button, or Auto-Play fever.
        /// </summary>
        public bool TriggerSupernovaBlast()
        {
            if (_state.InputLocked || _fsm.IsTransitioning || _fsm.CurrentState is not PuzzleInputState)
                return false;

            _state.InputLocked = true;
            ClearHint();
            var step = _board.TriggerBoardSupernovaStep(comboIndex: 5);
            RunPostStepCascadeAndEvaluateAsync(step, LevelToken).Forget();
            return true;
        }

        public void PlayUiClick()
        {
            _audio.Play("sfx_ui_click", AudioPlayOptions.DefaultUi);
        }

        // ===========================
        // SHARED CASCADE EXECUTION (Used by ResolveState & HammerState)
        // ===========================
        public async UniTask RunPostStepCascadeAndEvaluateAsync(BoardStepResult initialStep, CancellationToken ct)
        {
            int combo = 0;
            var currentStep = initialStep;

            while (currentStep != null && currentStep.HasClearedAny)
            {
                combo++;
                _state.Combo.Value = combo;
                _state.Score.Value += currentStep.ScoreGained;
                _state.IceRemaining.Value = _board.IceRemaining;

                bool hasSpecial = currentStep.WasSpecialCombo ||
                                  currentStep.TriggeredSpecials.Count > 0 ||
                                  currentStep.SpawnedSpecials.Count > 0;

                // Audio: Rising pitch chime on cascade + special blast SFX
                var matchOpt = AudioPlayOptions.DefaultSfx;
                matchOpt.Pitch = Mathf.Min(2.0f, 1.0f + 0.12f * (combo - 1));
                matchOpt.PitchVariance = 0.015f;
                _audio.Play("sfx_puz_match", matchOpt);

                if (hasSpecial)
                {
                    var spOpt = AudioPlayOptions.DefaultSfx;
                    spOpt.Pitch = Mathf.Min(1.6f, 0.95f + 0.08f * (combo - 1));
                    _audio.Play("sfx_puz_special", spOpt);
                }

                string bannerText;
                Color bannerColor;
                if (!string.IsNullOrEmpty(currentStep.ComboLabel))
                {
                    bannerText = $"{currentStep.ComboLabel} +{currentStep.ScoreGained}";
                    bannerColor = new Color(1f, 0.86f, 0.25f);
                }
                else if (combo >= 4)
                {
                    bannerText = $"SUPERNOVA x{combo}! +{currentStep.ScoreGained}";
                    bannerColor = new Color(1f, 0.34f, 0.14f);
                }
                else if (combo == 3)
                {
                    bannerText = $"LIGHTNING STORM x3! +{currentStep.ScoreGained}";
                    bannerColor = new Color(0.32f, 0.94f, 1f);
                }
                else if (combo == 2)
                {
                    bannerText = $"ON FIRE x2! +{currentStep.ScoreGained}";
                    bannerColor = new Color(1f, 0.68f, 0.18f);
                }
                else
                {
                    bannerText = $"+{currentStep.ScoreGained}";
                    bannerColor = Color.white;
                }

                _state.StatusMessage.Value = currentStep.IceBrokenCount > 0
                    ? $"{bannerText}  (Ice Broken: -{currentStep.IceBrokenCount})"
                    : bannerText;

                SpawnComboBannerHandler?.Invoke(currentStep.CenterPos.Row, currentStep.CenterPos.Col, bannerText, bannerColor);
                _bus.Publish(new PuzzleMatchClearedEvent(currentStep.ClearedCells.Count, combo));

                // Animate Pop + Burst VFX
                if (AnimatePopHandler != null)
                    await AnimatePopHandler(currentStep, ct);
                else
                    await UniTask.Delay(TimeSpan.FromMilliseconds(110), cancellationToken: ct);

                // Collapse & Refill + Gravity Fall animation
                var falls = _board.CollapseAndRefill();
                NotifyBoardChanged();

                if (AnimateDropHandler != null && falls.Count > 0)
                    await AnimateDropHandler(falls, ct);
                else
                    await UniTask.Delay(TimeSpan.FromMilliseconds(110), cancellationToken: ct);

                // Check for next cascade matches
                currentStep = _board.ResolveMatchesStep(-1, -1, -1, -1, combo + 1);
            }

            OnComboEndedHandler?.Invoke();

            // Free / Endless Mode: never end the run with Win or Out-of-Moves popups!
            if (!_state.EndlessMode.Value)
            {
                // Always check Win BEFORE Out-of-Moves (handles last-move cascade win cleanly!)
                if (_state.AreObjectivesMet())
                {
                    int movesBonus = _state.MovesLeft.Value * 150;
                    if (movesBonus > 0)
                    {
                        _state.Score.Value += movesBonus;
                        SpawnComboBannerHandler?.Invoke(_board.Size / 2, _board.Size / 2, $"MOVES BONUS +{movesBonus}!", new Color(0.4f, 1f, 0.55f));
                    }

                    int stars = Mathf.Max(1, _state.ComputeCurrentStars());
                    int coins = SaveWinProgress(_state.CurrentLevel.Value, stars);
                    _fsm.ChangeStateAsync<PuzzleEndState, LevelResultPayload>(
                        new LevelResultPayload(true, stars, movesBonus, coins), ct).Forget();
                    return;
                }

                if (_state.MovesLeft.Value <= 0)
                {
                    _fsm.ChangeStateAsync<PuzzleEndState, LevelResultPayload>(
                        new LevelResultPayload(false, 0), ct).Forget();
                    return;
                }
            }

            // Deadlock check
            if (!_board.FindBestValidMove(out _, out _, out _, out _))
            {
                _fsm.ChangeStateAsync<PuzzleDeadlockShuffleState>(ct).Forget();
                return;
            }

            _fsm.ChangeStateAsync<PuzzleInputState>(ct).Forget();
        }

        // ===========================
        // INPUT EVENT HANDLERS
        // ===========================
        private void HandleTileSelected(PuzzleTileSelectedEvent evt)
        {
            if (_state.InputLocked || _fsm.IsTransitioning) return;
            if (!_board.IsInBounds(evt.Row, evt.Col)) return;

            ClearHint();

            // Hammer booster active -> smash clicked tile!
            if (_state.HammerModeActive.Value)
            {
                _state.HammerModeActive.Value = false;
                if (_state.SaveData.HammerCount > 0)
                {
                    _state.SaveData.HammerCount--;
                    _state.SyncInventoryFromSave();
                    MarkProgressDirty();
                    _fsm.ChangeStateAsync<PuzzleBoosterHammerState, HammerRequestPayload>(
                        new HammerRequestPayload(evt.Row, evt.Col), LevelToken).Forget();
                }
                return;
            }

            if (_state.SelectedRow < 0)
            {
                _state.SelectedRow = evt.Row;
                _state.SelectedCol = evt.Col;
                PlayUiClick();
                NotifyBoardChanged();
                return;
            }

            if (_state.SelectedRow == evt.Row && _state.SelectedCol == evt.Col)
            {
                _state.SelectedRow = -1;
                _state.SelectedCol = -1;
                NotifyBoardChanged();
                return;
            }

            if (_board.AreAdjacent(_state.SelectedRow, _state.SelectedCol, evt.Row, evt.Col))
            {
                var payload = new SwapRequestPayload(_state.SelectedRow, _state.SelectedCol, evt.Row, evt.Col);
                _state.SelectedRow = -1;
                _state.SelectedCol = -1;
                _fsm.ChangeStateAsync<PuzzleResolveState, SwapRequestPayload>(payload, LevelToken).Forget();
            }
            else
            {
                _state.SelectedRow = evt.Row;
                _state.SelectedCol = evt.Col;
                PlayUiClick();
                NotifyBoardChanged();
            }
        }

        private void HandleSwipeRequested(PuzzleSwipeRequestedEvent evt)
        {
            if (_state.InputLocked || _fsm.IsTransitioning) return;
            if (_state.HammerModeActive.Value) return;
            if (!_board.AreAdjacent(evt.R1, evt.C1, evt.R2, evt.C2)) return;

            ClearHint();
            _state.SelectedRow = -1;
            _state.SelectedCol = -1;
            var payload = new SwapRequestPayload(evt.R1, evt.C1, evt.R2, evt.C2);
            _fsm.ChangeStateAsync<PuzzleResolveState, SwapRequestPayload>(payload, LevelToken).Forget();
        }

        private void CancelLevelOperations()
        {
            if (_levelCts != null)
            {
                _levelCts.Cancel();
                _levelCts.Dispose();
                _levelCts = null;
            }
        }

        public void Dispose()
        {
            CancelLevelOperations();
            _subs.Dispose();
        }
    }
}
