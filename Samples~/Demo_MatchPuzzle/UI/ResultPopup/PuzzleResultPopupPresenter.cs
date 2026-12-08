using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.UI;

namespace GameCore.Demo.MatchPuzzle
{
    public sealed class PuzzleResultPopupModel
    {
        public readonly bool Won;
        public readonly int LevelId;
        public readonly int Score;
        public readonly int Stars;
        public readonly int MovesBonus;
        public readonly int CoinsEarned;
        public readonly bool CanRescueWithExtraMoves;

        public PuzzleResultPopupModel(
            bool won, int levelId, int score, int stars,
            int movesBonus = 0, int coinsEarned = 0, bool canRescueWithExtraMoves = false)
        {
            Won = won;
            LevelId = levelId;
            Score = score;
            Stars = stars;
            MovesBonus = movesBonus;
            CoinsEarned = coinsEarned;
            CanRescueWithExtraMoves = canRescueWithExtraMoves;
        }
    }

    public sealed class PuzzleResultPopupPresenter : UIPresenterBase<PuzzleResultPopupView, PuzzleResultPopupModel>
    {
        private readonly PuzzleGameController _controller;
        private readonly IUIService _ui;
        private PuzzleResultPopupModel _current;

        public PuzzleResultPopupPresenter(PuzzleGameController controller, IUIService ui)
        {
            _controller = controller;
            _ui = ui;
        }

        protected override UniTask OnOpenAsync(PuzzleResultPopupModel model, CancellationToken ct)
        {
            _current = model;
            if (model != null) View.Render(model);
            View.OnActionClicked += HandleAction;
            View.OnRescueClicked += HandleRescue;
            return UniTask.CompletedTask;
        }

        protected override void OnClose()
        {
            View.OnActionClicked -= HandleAction;
            View.OnRescueClicked -= HandleRescue;
        }

        private void HandleAction()
        {
            _controller.PlayUiClick();
            int nextLevel = _current != null && _current.Won ? _current.LevelId + 1 : (_current?.LevelId ?? 1);
            _ui.Close<PuzzleResultPopupView>();
            _controller.StartLevelAsync(nextLevel).Forget();
        }

        private void HandleRescue()
        {
            _controller.UseExtraMovesBooster(fromDefeatPopup: true);
        }
    }
}
