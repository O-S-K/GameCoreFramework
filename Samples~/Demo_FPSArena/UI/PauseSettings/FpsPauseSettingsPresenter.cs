using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;

namespace GameCore.Demo.FPSArena
{
    public sealed class FpsPauseSettingsPresenter : UIPresenterBase<FpsPauseSettingsView, object>
    {
        private readonly FpsMatchState _state;
        private readonly FpsCombatSystem _combat;
        private readonly IUIService _ui;
        private readonly IStateMachine _fsm;

        public FpsPauseSettingsPresenter(FpsMatchState state, FpsCombatSystem combat, IUIService ui, IStateMachine fsm)
        {
            _state = state;
            _combat = combat;
            _ui = ui;
            _fsm = fsm;
        }

        protected override UniTask OnOpenAsync(object model, CancellationToken ct)
        {
            _combat.SetPaused(true);
            View.BindValues(_state.Settings, _state.Career);
            View.SensitivityChanged += OnSensitivityChanged;
            View.SfxVolumeChanged += OnSfxChanged;
            View.MusicVolumeChanged += OnMusicChanged;
            View.ResumeClicked += OnResume;
            View.ResetCareerClicked += OnResetCareer;
            View.QuitClicked += OnQuit;
            return UniTask.CompletedTask;
        }

        protected override void OnClose()
        {
            if (View != null)
            {
                View.SensitivityChanged -= OnSensitivityChanged;
                View.SfxVolumeChanged -= OnSfxChanged;
                View.MusicVolumeChanged -= OnMusicChanged;
                View.ResumeClicked -= OnResume;
                View.ResetCareerClicked -= OnResetCareer;
                View.QuitClicked -= OnQuit;
            }
            _combat.ApplySettingsAndSave();
            _combat.NotifyPauseClosed();
        }

        private void OnSensitivityChanged(float val) => _state.Settings.MouseSensitivity = val;

        private void OnSfxChanged(float val)
        {
            _state.Settings.SfxVol = val;
            _combat.ApplySettingsAndSave();
        }

        private void OnMusicChanged(float val)
        {
            _state.Settings.MusicVol = val;
            _combat.ApplySettingsAndSave();
        }

        private void OnResume() => _ui.Close<FpsPauseSettingsView>();

        private void OnResetCareer()
        {
            _combat.ResetCareer();
            View?.RenderCareer(_state.Career);
        }

        private void OnQuit()
        {
            _ui.Close<FpsPauseSettingsView>();
            _fsm.ChangeStateAsync<FpsWarmupState>().Forget();
        }
    }
}
