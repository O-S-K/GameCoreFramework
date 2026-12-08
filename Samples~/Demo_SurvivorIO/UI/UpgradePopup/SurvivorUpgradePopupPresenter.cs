using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.UI;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorUpgradePopupModel
    {
        public List<UpgradeConfig> Choices;
        public readonly Action<UpgradeConfig> OnChosen;
        public readonly Func<List<UpgradeConfig>, List<UpgradeConfig>> OnReroll;
        public readonly SurvivorRunState State;

        public SurvivorUpgradePopupModel(
            List<UpgradeConfig> choices,
            Action<UpgradeConfig> onChosen,
            Func<List<UpgradeConfig>, List<UpgradeConfig>> onReroll = null,
            SurvivorRunState state = null)
        {
            Choices = choices;
            OnChosen = onChosen;
            OnReroll = onReroll;
            State = state;
        }
    }

    public sealed class SurvivorUpgradePopupPresenter : UIPresenterBase<SurvivorUpgradePopupView, SurvivorUpgradePopupModel>
    {
        private readonly IUIService _ui;
        private SurvivorUpgradePopupModel _currentModel;
        private bool _committed;

        public SurvivorUpgradePopupPresenter(IUIService ui) => _ui = ui;

        protected override UniTask OnOpenAsync(SurvivorUpgradePopupModel model, CancellationToken ct)
        {
            _currentModel = model;
            _committed = false;
            RefreshView();
            View.OnCardSelected += HandleCardSelected;
            View.OnRerollClicked += HandleReroll;
            return UniTask.CompletedTask;
        }

        protected override void OnClose()
        {
            if (View != null)
            {
                View.OnCardSelected -= HandleCardSelected;
                View.OnRerollClicked -= HandleReroll;
            }
        }

        private void RefreshView()
        {
            if (View == null || _currentModel == null) return;
            bool canReroll = _currentModel.OnReroll != null && _currentModel.State != null;
            int rerolls = _currentModel.State != null ? _currentModel.State.RerollsLeft.Value : 0;
            View.RenderChoices(_currentModel.Choices, _currentModel.State, rerolls, canReroll);
        }

        private void HandleReroll()
        {
            if (_committed || _currentModel?.OnReroll == null) return;
            _currentModel.Choices = _currentModel.OnReroll.Invoke(_currentModel.Choices);
            RefreshView();
        }

        private void HandleCardSelected(int index)
        {
            if (_committed) return;
            _committed = true;
            if (_currentModel != null && _currentModel.Choices != null && index >= 0 && index < _currentModel.Choices.Count)
                _currentModel.OnChosen?.Invoke(_currentModel.Choices[index]);
            _ui.Close<SurvivorUpgradePopupView>();
        }
    }
}
