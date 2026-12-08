using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    public sealed class FpsWarmupState : IState, ITickable
    {
        private readonly FpsMatchState _state;
        private readonly FpsCombatSystem _combat;
        private readonly IStateMachine _fsm;
        private readonly IEventBus _bus;
        private float _timer;

        public FpsWarmupState(FpsMatchState state, FpsCombatSystem combat, IStateMachine fsm, IEventBus bus)
        {
            _state = state;
            _combat = combat;
            _fsm = fsm;
            _bus = bus;
        }

        public UniTask EnterAsync(CancellationToken ct)
        {
            _timer = 3.0f;
            _combat.CombatEnabled = false;
            _combat.ResetRoundEntities();
            _state.RoundTimerSeconds.Value = _timer;
            _state.PhaseBanner.Value = $"ROUND {_state.RoundNumber.Value} — WARMUP (Press B for Loadout)";
            _bus.Publish(new FpsRoundPhaseEvent("Warmup", _state.RoundNumber.Value, _timer), sticky: true);
            return UniTask.CompletedTask;
        }

        public void Tick(float dt)
        {
            _timer -= dt;
            _state.RoundTimerSeconds.Value = Mathf.Max(0f, _timer);
            if (_timer <= 0f)
                _fsm.ChangeStateAsync<FpsCombatRoundState>().Forget();
        }

        public UniTask ExitAsync(CancellationToken ct) => UniTask.CompletedTask;
    }
}
