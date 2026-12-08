using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.UI;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorGameOverModel
    {
        public readonly bool IsVictory;
        public readonly int Kills;
        public readonly int Wave;
        public readonly float ElapsedSeconds;
        public readonly int GoldEarned;
        public readonly int TotalGold;
        public readonly bool IsNewRecord;
        public readonly Action OnRetry;

        public SurvivorGameOverModel(bool isVictory, int kills, int wave, float elapsedSeconds, int goldEarned, int totalGold, bool isNewRecord, Action onRetry)
        {
            IsVictory = isVictory;
            Kills = kills;
            Wave = wave;
            ElapsedSeconds = elapsedSeconds;
            GoldEarned = goldEarned;
            TotalGold = totalGold;
            IsNewRecord = isNewRecord;
            OnRetry = onRetry;
        }
    }

    public sealed class SurvivorGameOverPopupPresenter : UIPresenterBase<SurvivorGameOverPopupView, SurvivorGameOverModel>
    {
        private readonly IUIService _ui;
        private SurvivorGameOverModel _model;

        public SurvivorGameOverPopupPresenter(IUIService ui) => _ui = ui;

        protected override UniTask OnOpenAsync(SurvivorGameOverModel model, CancellationToken ct)
        {
            _model = model;
            View.Render(model);
            View.OnRetryClicked += HandleRetry;
            return UniTask.CompletedTask;
        }

        protected override void OnClose()
        {
            if (View != null) View.OnRetryClicked -= HandleRetry;
        }

        private void HandleRetry()
        {
            _ui.Close<SurvivorGameOverPopupView>();
            _model?.OnRetry?.Invoke();
        }
    }
}
