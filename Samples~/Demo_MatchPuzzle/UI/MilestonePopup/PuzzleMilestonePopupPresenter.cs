using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.UI;

namespace GameCore.Demo.MatchPuzzle
{
    public sealed class PuzzleMilestonePopupModel
    {
        public readonly int MilestoneLevel;
        public readonly int Coins;
        public readonly int Hammers;
        public readonly int Shuffles;
        public readonly int ExtraMoves;

        public PuzzleMilestonePopupModel(int level, int coins, int hammers, int shuffles, int extraMoves)
        {
            MilestoneLevel = level;
            Coins = coins;
            Hammers = hammers;
            Shuffles = shuffles;
            ExtraMoves = extraMoves;
        }
    }

    public sealed class PuzzleMilestonePopupPresenter : UIPresenterBase<PuzzleMilestonePopupView, PuzzleMilestonePopupModel>
    {
        private readonly PuzzleGameController _controller;
        private readonly IAudioService _audio;
        private readonly IUIService _ui;

        public PuzzleMilestonePopupPresenter(PuzzleGameController controller, IAudioService audio, IUIService ui)
        {
            _controller = controller;
            _audio = audio;
            _ui = ui;
        }

        protected override UniTask OnOpenAsync(PuzzleMilestonePopupModel model, CancellationToken ct)
        {
            if (model != null) View.Render(model);
            _audio.Play("sfx_puz_win", AudioPlayOptions.DefaultUi);
            View.OnClaimClicked += HandleClaim;
            return UniTask.CompletedTask;
        }

        protected override void OnClose() => View.OnClaimClicked -= HandleClaim;

        private void HandleClaim()
        {
            _controller.PlayUiClick();
            _ui.Close<PuzzleMilestonePopupView>();
        }
    }
}
