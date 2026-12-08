using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.MatchPuzzle
{
    /// <summary>
    /// State 4: Deadlock detection &amp; Shuffle booster state.
    /// </summary>
    public sealed class PuzzleDeadlockShuffleState : IState
    {
        private readonly PuzzleBoardEngine _board;
        private readonly PuzzleSessionState _state;
        private readonly PuzzleGameController _controller;
        private readonly IStateMachine _fsm;
        private readonly IAudioService _audio;

        public PuzzleDeadlockShuffleState(
            PuzzleBoardEngine board,
            PuzzleSessionState state,
            PuzzleGameController controller,
            IStateMachine fsm,
            IAudioService audio)
        {
            _board = board;
            _state = state;
            _controller = controller;
            _fsm = fsm;
            _audio = audio;
        }

        public async UniTask EnterAsync(CancellationToken ct)
        {
            _state.InputLocked = true;
            _state.StatusMessage.Value = "NO MOVES! SHUFFLING...";
            _controller.SpawnComboBannerHandler?.Invoke(_board.Size / 2, _board.Size / 2, "SHUFFLING!", new Color(0.55f, 0.85f, 1f));
            _audio.Play("sfx_puz_swap", AudioPlayOptions.DefaultSfx);

            if (_controller.AnimateShuffleHandler != null)
                await _controller.AnimateShuffleHandler(ct);
            else
                await UniTask.Delay(TimeSpan.FromMilliseconds(260), cancellationToken: ct);

            _board.AutoShuffle();
            _controller.NotifyBoardChanged();
            _state.StatusMessage.Value = "Board shuffled! Fresh moves ready.";
            _fsm.ChangeStateAsync<PuzzleInputState>(ct).Forget();
        }

        public UniTask ExitAsync(CancellationToken ct) => UniTask.CompletedTask;
    }
}
