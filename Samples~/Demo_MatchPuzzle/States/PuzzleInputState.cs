using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;

namespace GameCore.Demo.MatchPuzzle
{
    /// <summary>
    /// State 1: Idle player input state with 4-second ITickable Idle Hint timer.
    /// </summary>
    public sealed class PuzzleInputState : IState, ITickable
    {
        private const float IdleHintSeconds = 4.0f;
        private const float AutoMoveDelaySeconds = 0.08f;

        private readonly PuzzleBoardEngine _board;
        private readonly PuzzleSessionState _state;
        private readonly PuzzleGameController _controller;
        private float _idleElapsed;

        public PuzzleInputState(PuzzleBoardEngine board, PuzzleSessionState state, PuzzleGameController controller)
        {
            _board = board;
            _state = state;
            _controller = controller;
        }

        public UniTask EnterAsync(CancellationToken ct)
        {
            _idleElapsed = 0f;
            _state.InputLocked = false;
            _controller.ClearHint();
            return UniTask.CompletedTask;
        }

        public void Tick(float deltaTime)
        {
            if (_state.InputLocked || _state.HammerModeActive.Value)
                return;

            _idleElapsed += deltaTime;

            // Auto-Play mode: rapidly chain best moves & periodic Supernova blasts!
            if (_state.AutoPlayActive.Value)
            {
                if (_idleElapsed >= AutoMoveDelaySeconds)
                {
                    _idleElapsed = 0f;
                    _controller.ExecuteAutoPlayMove();
                }
                return;
            }

            if (_state.HintActive) return;

            if (_idleElapsed >= IdleHintSeconds)
            {
                if (_board.FindBestValidMove(out int r1, out int c1, out int r2, out int c2))
                    _controller.ShowHint(r1, c1, r2, c2);
            }
        }

        public UniTask ExitAsync(CancellationToken ct)
        {
            _idleElapsed = 0f;
            _state.InputLocked = true;
            _controller.ClearHint();
            return UniTask.CompletedTask;
        }
    }
}
