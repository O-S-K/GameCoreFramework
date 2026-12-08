using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;

namespace GameCore.Demo.MatchPuzzle
{
    public readonly struct LevelResultPayload
    {
        public readonly bool Won;
        public readonly int Stars;
        public readonly int MovesBonus;
        public readonly int CoinsEarned;

        public LevelResultPayload(bool won, int stars, int movesBonus = 0, int coinsEarned = 0)
        {
            Won = won;
            Stars = stars;
            MovesBonus = movesBonus;
            CoinsEarned = coinsEarned;
        }
    }

    /// <summary>
    /// State 5: Level End state -> Priority Popup Queue (Result [100] + Milestone Chest every 5 levels [80]).
    /// </summary>
    public sealed class PuzzleEndState : IState<LevelResultPayload>
    {
        private readonly PuzzleSessionState _state;
        private readonly PuzzleGameController _controller;
        private readonly IUIService _ui;
        private readonly IAudioService _audio;

        public PuzzleEndState(
            PuzzleSessionState state,
            PuzzleGameController controller,
            IUIService ui,
            IAudioService audio)
        {
            _state = state;
            _controller = controller;
            _ui = ui;
            _audio = audio;
        }

        public UniTask EnterAsync(CancellationToken ct) => UniTask.CompletedTask;

        public async UniTask EnterAsync(LevelResultPayload result, CancellationToken ct)
        {
            _state.InputLocked = true;

            if (result.Won)
                _audio.Play("sfx_puz_win", AudioPlayOptions.DefaultUi);
            else
                _audio.Play("sfx_puz_invalid", AudioPlayOptions.DefaultUi);

            // Priority 100: Level Result Popup
            var resultModel = new PuzzleResultPopupModel(
                result.Won,
                _state.CurrentLevel.Value,
                _state.Score.Value,
                result.Stars,
                result.MovesBonus,
                result.CoinsEarned,
                _state.SaveData.ExtraMovesCount > 0);

            await _ui.EnqueueAsync<PuzzleResultPopupView>(resultModel, priority: 100, ct: ct);

            // Priority 80: Milestone Chest every 5 levels (opens automatically right after Result closes!)
            if (result.Won && _controller.TryClaimMilestoneChest(_state.CurrentLevel.Value, out var chestModel))
            {
                await _ui.EnqueueAsync<PuzzleMilestonePopupView>(chestModel, priority: 80, ct: ct);
            }
        }

        public UniTask ExitAsync(CancellationToken ct) => UniTask.CompletedTask;
    }
}
