using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;

namespace GameCore.Demo.MatchPuzzle
{
    public readonly struct HammerRequestPayload
    {
        public readonly int Row;
        public readonly int Col;

        public HammerRequestPayload(int row, int col)
        {
            Row = row;
            Col = col;
        }
    }

    /// <summary>
    /// State 3: Active Hammer Booster smash state (does not consume a Move).
    /// </summary>
    public sealed class PuzzleBoosterHammerState : IState<HammerRequestPayload>
    {
        private readonly PuzzleBoardEngine _board;
        private readonly PuzzleSessionState _state;
        private readonly PuzzleGameController _controller;
        private readonly IAudioService _audio;

        public PuzzleBoosterHammerState(
            PuzzleBoardEngine board,
            PuzzleSessionState state,
            PuzzleGameController controller,
            IAudioService audio)
        {
            _board = board;
            _state = state;
            _controller = controller;
            _audio = audio;
        }

        public UniTask EnterAsync(CancellationToken ct) => UniTask.CompletedTask;

        public async UniTask EnterAsync(HammerRequestPayload req, CancellationToken ct)
        {
            _state.InputLocked = true;
            _audio.Play("sfx_puz_special", AudioPlayOptions.DefaultSfx);
            var step = _board.ApplyHammerStep(req.Row, req.Col);
            await _controller.RunPostStepCascadeAndEvaluateAsync(step, ct);
        }

        public UniTask ExitAsync(CancellationToken ct) => UniTask.CompletedTask;
    }
}
