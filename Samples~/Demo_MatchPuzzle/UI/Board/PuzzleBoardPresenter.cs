using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;
using UnityEngine;

namespace GameCore.Demo.MatchPuzzle
{
    public sealed class PuzzleVfxPrefabs
    {
        public readonly GameObject BurstVfxPrefab;
        public readonly GameObject FloatingBannerPrefab;

        public PuzzleVfxPrefabs(GameObject burstVfxPrefab, GameObject floatingBannerPrefab)
        {
            BurstVfxPrefab = burstVfxPrefab;
            FloatingBannerPrefab = floatingBannerPrefab;
        }
    }

    public sealed class PuzzleBoardPresenter : UIPresenterBase<PuzzleBoardView, object>
    {
        private readonly PuzzleBoardEngine _board;
        private readonly PuzzleSessionState _state;
        private readonly PuzzleGameController _controller;
        private readonly IUIService _ui;
        private readonly IEventBus _bus;
        private readonly IPrefabPoolService _pool;
        private readonly GameObject _burstVfxPrefab;
        private readonly GameObject _floatingBannerPrefab;

        public PuzzleBoardPresenter(
            PuzzleBoardEngine board,
            PuzzleSessionState state,
            PuzzleGameController controller,
            IUIService ui,
            IEventBus bus,
            IPrefabPoolService pool,
            PuzzleVfxPrefabs vfxPrefabs = null)
        {
            _board = board;
            _state = state;
            _controller = controller;
            _ui = ui;
            _bus = bus;
            _pool = pool;
            _burstVfxPrefab = vfxPrefabs?.BurstVfxPrefab;
            _floatingBannerPrefab = vfxPrefabs?.FloatingBannerPrefab;
        }

        protected override UniTask OnOpenAsync(object model, CancellationToken ct)
        {
            View.InjectRuntimeDependencies(_pool, _burstVfxPrefab, _floatingBannerPrefab);

            void RefreshHud() => View.RenderHud(
                _state.CurrentLevel.Value,
                _state.ChapterName.Value,
                _state.Score.Value,
                _state.TargetScore.Value,
                _state.Star2Score.Value,
                _state.Star3Score.Value,
                _state.MovesLeft.Value,
                _state.IceRemaining.Value,
                _state.IceTotal.Value,
                _state.Coins.Value,
                _state.EndlessMode.Value);

            void RefreshBoosters() => View.RenderBoosters(
                _state.HammerCount.Value,
                _state.ShuffleCount.Value,
                _state.ExtraMovesCount.Value,
                _state.HammerModeActive.Value);

            void RefreshSandbox() => View.RenderSandboxControls(
                _state.EndlessMode.Value,
                _state.AutoPlayActive.Value);

            Subscriptions.Add(_state.CurrentLevel.Subscribe(_ => RefreshHud(), invokeImmediately: true));
            Subscriptions.Add(_state.ChapterName.Subscribe(_ => RefreshHud()));
            Subscriptions.Add(_state.Score.Subscribe(_ => RefreshHud()));
            Subscriptions.Add(_state.TargetScore.Subscribe(_ => RefreshHud()));
            Subscriptions.Add(_state.MovesLeft.Subscribe(_ => RefreshHud()));
            Subscriptions.Add(_state.IceRemaining.Subscribe(_ => RefreshHud()));
            Subscriptions.Add(_state.IceTotal.Subscribe(_ => RefreshHud()));
            Subscriptions.Add(_state.Coins.Subscribe(_ => RefreshHud()));
            Subscriptions.Add(_state.EndlessMode.Subscribe(_ => { RefreshHud(); RefreshSandbox(); }, invokeImmediately: true));
            Subscriptions.Add(_state.AutoPlayActive.Subscribe(_ => RefreshSandbox(), invokeImmediately: true));

            Subscriptions.Add(_state.HammerCount.Subscribe(_ => RefreshBoosters(), invokeImmediately: true));
            Subscriptions.Add(_state.ShuffleCount.Subscribe(_ => RefreshBoosters()));
            Subscriptions.Add(_state.ExtraMovesCount.Subscribe(_ => RefreshBoosters()));
            Subscriptions.Add(_state.HammerModeActive.Subscribe(_ => RefreshBoosters()));

            Subscriptions.Add(_state.StatusMessage.Subscribe(View.RenderStatus, invokeImmediately: true));

            _controller.OnBoardVisualRefreshRequested += HandleBoardRefresh;
            _controller.AnimateSwapHandler = View.AnimateSwapAsync;
            _controller.AnimatePopHandler = View.AnimatePopAsync;
            _controller.AnimateDropHandler = View.AnimateDropAsync;
            _controller.AnimateShuffleHandler = View.AnimateShuffleAsync;
            _controller.SpawnComboBannerHandler = View.SpawnComboBanner;
            _controller.OnComboEndedHandler = View.CoolDownComboHeat;

            View.OnTileClicked += HandleTileClicked;
            View.OnTileSwiped += HandleTileSwiped;
            View.OnLevelsClicked += HandleLevelsClicked;
            View.OnExportXmlClicked += HandleExportXml;
            View.OnImportXmlClicked += HandleImportXml;
            View.OnSettingsClicked += HandleSettingsClicked;
            View.OnHammerClicked += HandleHammerClicked;
            View.OnShuffleClicked += HandleShuffleClicked;
            View.OnExtraMovesClicked += HandleExtraMovesClicked;
            View.OnSupernovaHotkeyPressed += HandleSupernovaHotkey;
            View.OnEndlessModeToggled += HandleEndlessModeToggled;
            View.OnAutoPlayToggled += HandleAutoPlayToggled;

            HandleBoardRefresh();
            return UniTask.CompletedTask;
        }

        protected override void OnClose()
        {
            _controller.OnBoardVisualRefreshRequested -= HandleBoardRefresh;
            if (_controller.AnimateSwapHandler == (Func<int, int, int, int, bool, CancellationToken, UniTask>)View.AnimateSwapAsync)
                _controller.AnimateSwapHandler = null;
            if (_controller.AnimatePopHandler == (Func<BoardStepResult, CancellationToken, UniTask>)View.AnimatePopAsync)
                _controller.AnimatePopHandler = null;
            if (_controller.AnimateDropHandler == (Func<List<FallMoveInfo>, CancellationToken, UniTask>)View.AnimateDropAsync)
                _controller.AnimateDropHandler = null;
            if (_controller.AnimateShuffleHandler == (Func<CancellationToken, UniTask>)View.AnimateShuffleAsync)
                _controller.AnimateShuffleHandler = null;
            if (_controller.SpawnComboBannerHandler == (Action<int, int, string, Color>)View.SpawnComboBanner)
                _controller.SpawnComboBannerHandler = null;
            if (_controller.OnComboEndedHandler == (Action)View.CoolDownComboHeat)
                _controller.OnComboEndedHandler = null;

            View.OnTileClicked -= HandleTileClicked;
            View.OnTileSwiped -= HandleTileSwiped;
            View.OnLevelsClicked -= HandleLevelsClicked;
            View.OnExportXmlClicked -= HandleExportXml;
            View.OnImportXmlClicked -= HandleImportXml;
            View.OnSettingsClicked -= HandleSettingsClicked;
            View.OnHammerClicked -= HandleHammerClicked;
            View.OnShuffleClicked -= HandleShuffleClicked;
            View.OnExtraMovesClicked -= HandleExtraMovesClicked;
            View.OnSupernovaHotkeyPressed -= HandleSupernovaHotkey;
            View.OnEndlessModeToggled -= HandleEndlessModeToggled;
            View.OnAutoPlayToggled -= HandleAutoPlayToggled;
        }

        private void HandleBoardRefresh()
        {
            if (_board.Cells == null) return;
            View.RenderBoard(
                _board.Cells,
                _board.Size,
                _state.SelectedRow,
                _state.SelectedCol,
                _state.HintActive,
                _state.HintR1,
                _state.HintC1,
                _state.HintR2,
                _state.HintC2);
        }

        private void HandleTileClicked(int r, int c) => _bus.Publish(new PuzzleTileSelectedEvent(r, c));
        private void HandleTileSwiped(int r1, int c1, int r2, int c2) => _bus.Publish(new PuzzleSwipeRequestedEvent(r1, c1, r2, c2));
        private void HandleLevelsClicked() { _controller.PlayUiClick(); _ui.Open<PuzzleLevelSelectPopupView>(); }
        private void HandleExportXml() => _controller.ExportCurrentLevelAsXml();
        private void HandleImportXml() => _controller.ImportCustomLevelFromXml();
        private void HandleSettingsClicked() { _controller.PlayUiClick(); _ui.Open<PuzzleSettingsPopupView>(); }
        private void HandleHammerClicked() => _controller.ToggleHammerBooster();
        private void HandleShuffleClicked() => _controller.UseShuffleBooster();
        private void HandleExtraMovesClicked() => _controller.UseExtraMovesBooster(fromDefeatPopup: false);
        private void HandleSupernovaHotkey() => _controller.TriggerSupernovaBlast();
        private void HandleEndlessModeToggled() => _controller.ToggleEndlessMode();
        private void HandleAutoPlayToggled() => _controller.ToggleAutoPlay();
    }
}
