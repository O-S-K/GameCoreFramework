using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;

namespace GameCore.Demo.FPSArena
{
    public sealed class FpsRoundEndState : IState
    {
        private readonly FpsMatchState _state;
        private readonly FpsCombatSystem _combat;
        private readonly IStateMachine _fsm;
        private readonly ITimeService _time;
        private readonly IEventBus _bus;

        public FpsRoundEndState(FpsMatchState state, IStateMachine fsm)
            : this(state, null, fsm, null, null)
        {
        }

        public FpsRoundEndState(
            FpsMatchState state,
            FpsCombatSystem combat,
            IStateMachine fsm,
            ITimeService time,
            IEventBus bus)
        {
            _state = state;
            _combat = combat;
            _fsm = fsm;
            _time = time;
            _bus = bus;
        }

        public async UniTask EnterAsync(CancellationToken ct)
        {
            bool playerWon = _state.PlayerScore.Value >= _state.BotScore.Value;
            int roundBonus = playerWon ? 1200 : 800;
            _state.Credits.Value += roundBonus;
            _state.Career.CreditsEarned += roundBonus;

            string winner = playerWon ? "ROUND VICTORY" : "SQUAD DEFEATED";
            _state.PhaseBanner.Value = $"{winner} (+{roundBonus} Cr) | Career: {_state.Career.TotalKills}K / {_state.Career.TotalDeaths}D (HS {_state.Career.GetHeadshotPercent():0}%)";
            _bus?.Publish(new FpsRoundPhaseEvent("RoundEnd", _state.RoundNumber.Value, 3.2f), sticky: true);
            _combat?.SaveCareerDirty();

            // Slow-Mo Killcam at 0.25x with guaranteed unscaled restore in finally!
            try
            {
                _time?.SetTimeScale(0.25f, syncUnityTimeScale: false);
                await UniTask.Delay(TimeSpan.FromSeconds(1.5f), DelayType.UnscaledDeltaTime, cancellationToken: ct);
            }
            finally
            {
                _time?.SetTimeScale(1.0f, syncUnityTimeScale: false);
            }

            await UniTask.Delay(TimeSpan.FromSeconds(1.8f), DelayType.UnscaledDeltaTime, cancellationToken: ct);
            _state.RoundNumber.Value++;
            _fsm.ChangeStateAsync<FpsWarmupState>(ct).Forget();
        }

        public UniTask ExitAsync(CancellationToken ct)
        {
            _time?.SetTimeScale(1.0f, syncUnityTimeScale: false);
            return UniTask.CompletedTask;
        }
    }
}
