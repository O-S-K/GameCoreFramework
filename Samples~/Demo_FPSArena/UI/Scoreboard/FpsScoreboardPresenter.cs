using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.UI;

namespace GameCore.Demo.FPSArena
{
    public sealed class FpsScoreboardPresenter : UIPresenterBase<FpsScoreboardView, object>
    {
        private readonly FpsMatchState _state;

        public FpsScoreboardPresenter(FpsMatchState state) => _state = state;

        protected override UniTask OnOpenAsync(object model, CancellationToken ct)
        {
            void Refresh() => View.RenderTable(_state.RoundNumber.Value, _state.PlayerScore.Value, _state.BotScore.Value, _state.ScoreboardRows, _state.Career);

            Subscriptions.Add(_state.ScoreboardRows.Subscribe(_ => Refresh()));
            Subscriptions.Add(_state.PlayerScore.Subscribe(_ => Refresh()));
            Subscriptions.Add(_state.BotScore.Subscribe(_ => Refresh()));
            Subscriptions.Add(_state.RoundNumber.Subscribe(_ => Refresh()));
            Refresh();
            return UniTask.CompletedTask;
        }
    }
}
