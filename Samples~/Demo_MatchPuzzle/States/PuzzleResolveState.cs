using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.MatchPuzzle
{
    public readonly struct SwapRequestPayload
    {
        public readonly int R1, C1, R2, C2;

        public SwapRequestPayload(int r1, int c1, int r2, int c2)
        {
            R1 = r1;
            C1 = c1;
            R2 = r2;
            C2 = c2;
        }
    }

    /// <summary>
    /// State 2: Swap validation (smooth swap + bounce-back on invalid), Special x Special combo,
    /// and Match-3/4/5/L/T cascade resolution with rising pitch audio.
    /// </summary>
    public sealed class PuzzleResolveState : IState<SwapRequestPayload>
    {
        private readonly PuzzleBoardEngine _board;
        private readonly PuzzleSessionState _state;
        private readonly PuzzleGameController _controller;
        private readonly IStateMachine _fsm;
        private readonly IAudioService _audio;

        public PuzzleResolveState(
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

        public UniTask EnterAsync(CancellationToken ct) => UniTask.CompletedTask;

        public async UniTask EnterAsync(SwapRequestPayload swap, CancellationToken ct)
        {
            _state.InputLocked = true;
            _audio.Play("sfx_puz_swap", AudioPlayOptions.DefaultSfx);

            bool isSpecialCombo = _board.IsSpecialSwap(swap.R1, swap.C1, swap.R2, swap.C2);

            // Check validity before deciding bounce-back vs commit
            _board.Swap(swap.R1, swap.C1, swap.R2, swap.C2);
            bool validMove = isSpecialCombo || _board.FindAllMatches().Count > 0;

            if (!validMove)
            {
                // Revert model immediately, play smooth bounce-back animation + invalid SFX
                _board.Swap(swap.R1, swap.C1, swap.R2, swap.C2);
                _audio.Play("sfx_puz_invalid", AudioPlayOptions.DefaultSfx);
                _state.StatusMessage.Value = "No match! Try another swap.";

                if (_controller.AnimateSwapHandler != null)
                    await _controller.AnimateSwapHandler(swap.R1, swap.C1, swap.R2, swap.C2, true, ct);
                else
                    await UniTask.Delay(TimeSpan.FromMilliseconds(140), cancellationToken: ct);

                _controller.NotifyBoardChanged();
                _fsm.ChangeStateAsync<PuzzleInputState>(ct).Forget();
                return;
            }

            // Valid swap: animate forward swap then render swapped board
            if (_controller.AnimateSwapHandler != null)
                await _controller.AnimateSwapHandler(swap.R1, swap.C1, swap.R2, swap.C2, false, ct);
            else
                await UniTask.Delay(TimeSpan.FromMilliseconds(100), cancellationToken: ct);

            _controller.NotifyBoardChanged();
            if (!_state.EndlessMode.Value)
                _state.MovesLeft.Value = Mathf.Max(0, _state.MovesLeft.Value - 1);

            BoardStepResult firstStep = isSpecialCombo
                ? _board.ResolveSpecialComboStep(swap.R1, swap.C1, swap.R2, swap.C2, comboIndex: 1)
                : _board.ResolveMatchesStep(swap.R1, swap.C1, swap.R2, swap.C2, comboIndex: 1);

            await _controller.RunPostStepCascadeAndEvaluateAsync(firstStep, ct);
        }

        public UniTask ExitAsync(CancellationToken ct) => UniTask.CompletedTask;
    }
}
