using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    public sealed class FpsCombatRoundState : IState, ITickable
    {
        private readonly FpsMatchState _state;
        private readonly FpsCombatSystem _combat;
        private readonly IStateMachine _fsm;
        private readonly IEventBus _bus;
        private float _roundTimer;

        public FpsCombatRoundState(FpsMatchState state, FpsCombatSystem combat, IStateMachine fsm, IEventBus bus)
        {
            _state = state;
            _combat = combat;
            _fsm = fsm;
            _bus = bus;
        }

        public UniTask EnterAsync(CancellationToken ct)
        {
            _roundTimer = 90f;
            _combat.CombatEnabled = true;
            _state.RoundTimerSeconds.Value = _roundTimer;
            _state.PhaseBanner.Value = $"ROUND {_state.RoundNumber.Value} — ELIMINATE SQUAD (First to {_state.TargetScoreToWinRound})";
            _bus.Publish(new FpsRoundPhaseEvent("Combat", _state.RoundNumber.Value, _roundTimer), sticky: true);
            return UniTask.CompletedTask;
        }

        public void Tick(float dt)
        {
            _roundTimer -= dt;
            _state.RoundTimerSeconds.Value = Mathf.Max(0f, _roundTimer);

            if (_roundTimer <= 0f ||
                _state.PlayerScore.Value >= _state.TargetScoreToWinRound ||
                _state.BotScore.Value >= _state.TargetScoreToWinRound)
            {
                _fsm.ChangeStateAsync<FpsRoundEndState>().Forget();
            }
        }

        public UniTask ExitAsync(CancellationToken ct)
        {
            _combat.CombatEnabled = false;
            return UniTask.CompletedTask;
        }
    }
}
