using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.UI;
using UnityEngine;

namespace GameCore.Demo.MatchPuzzle
{
    public sealed class PuzzleLevelSelectPresenter : UIPresenterBase<PuzzleLevelSelectPopupView, object>
    {
        private readonly PuzzleSessionState _state;
        private readonly PuzzleGameController _controller;
        private readonly IUIService _ui;

        public PuzzleLevelSelectPresenter(PuzzleSessionState state, PuzzleGameController controller, IUIService ui)
        {
            _state = state;
            _controller = controller;
            _ui = ui;
        }

        protected override async UniTask OnOpenAsync(object model, CancellationToken ct)
        {
            int totalStars = 0;
            if (_state.SaveData?.StarsByLevel != null)
            {
                foreach (var kv in _state.SaveData.StarsByLevel)
                    totalStars += kv.Value;
            }
            int highest = _state.SaveData != null ? _state.SaveData.HighestUnlockedLevel : 1;
            View.RenderSummary(totalStars, highest);

            Subscriptions.Add(View.Grid.Bind(_state.LevelCatalogItems, resetPosition: false));
            View.OnCloseClicked += HandleClose;
            View.OnJumpToCurrentClicked += HandleJumpToCurrent;

            int currentIdx = Mathf.Clamp(highest - 1, 0, Mathf.Max(0, _state.LevelCatalogItems.Count - 1));
            await View.Grid.JumpToIndexAsync(currentIdx, duration: 0.25f, alignment: ScrollAlignment.Center, useUnscaledTime: true, ct: ct);
        }

        protected override void OnClose()
        {
            View.OnCloseClicked -= HandleClose;
            View.OnJumpToCurrentClicked -= HandleJumpToCurrent;
        }

        private void HandleJumpToCurrent()
        {
            _controller.PlayUiClick();
            int highest = _state.SaveData != null ? _state.SaveData.HighestUnlockedLevel : 1;
            int idx = Mathf.Clamp(highest - 1, 0, Mathf.Max(0, _state.LevelCatalogItems.Count - 1));
            View.Grid.JumpToIndexAsync(idx, duration: 0.3f, alignment: ScrollAlignment.Center, useUnscaledTime: true, ct: ViewToken).Forget();
        }

        private void HandleClose()
        {
            _controller.PlayUiClick();
            _ui.Close<PuzzleLevelSelectPopupView>();
        }
    }
}
