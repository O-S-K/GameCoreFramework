using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;

namespace GameCore.Demo.MatchPuzzle
{
    public sealed class PuzzleSettingsPopupPresenter : UIPresenterBase<PuzzleSettingsPopupView, object>
    {
        private readonly PuzzleSessionState _state;
        private readonly PuzzleGameController _controller;
        private readonly IAudioService _audio;
        private readonly ITimeService _time;
        private readonly IUIService _ui;

        public PuzzleSettingsPopupPresenter(
            PuzzleSessionState state,
            PuzzleGameController controller,
            IAudioService audio,
            ITimeService time,
            IUIService ui)
        {
            _state = state;
            _controller = controller;
            _audio = audio;
            _time = time;
            _ui = ui;
        }

        protected override UniTask OnOpenAsync(object model, CancellationToken ct)
        {
            _time.SetPaused(true);
            RefreshVolumes();

            View.OnMusicVolumeChanged += HandleMusicChanged;
            View.OnSfxVolumeChanged += HandleSfxChanged;
            View.OnResetSaveClicked += HandleResetSave;
            View.OnRestartLevelClicked += HandleRestartLevel;
            View.OnResumeClicked += HandleResume;
            return UniTask.CompletedTask;
        }

        protected override void OnClose()
        {
            View.OnMusicVolumeChanged -= HandleMusicChanged;
            View.OnSfxVolumeChanged -= HandleSfxChanged;
            View.OnResetSaveClicked -= HandleResetSave;
            View.OnRestartLevelClicked -= HandleRestartLevel;
            View.OnResumeClicked -= HandleResume;
            _time.SetPaused(false);
        }

        private void RefreshVolumes()
        {
            View.RenderVolumes(
                _audio.GetChannelVolume(AudioChannel.Music),
                _audio.GetChannelVolume(AudioChannel.Sfx));
        }

        private void HandleMusicChanged(float v)
        {
            _audio.SetChannelVolume(AudioChannel.Music, v);
            RefreshVolumes();
        }

        private void HandleSfxChanged(float v)
        {
            _audio.SetChannelVolume(AudioChannel.Sfx, v);
            _audio.SetChannelVolume(AudioChannel.Ui, v);
            RefreshVolumes();
        }

        private void HandleRestartLevel()
        {
            _controller.PlayUiClick();
            _ui.Close<PuzzleSettingsPopupView>();
            _controller.StartLevelAsync(_state.CurrentLevel.Value).Forget();
        }

        private void HandleResetSave()
        {
            _controller.PlayUiClick();
            _ui.Close<PuzzleSettingsPopupView>();
            _controller.ResetAllProgress();
        }

        private void HandleResume()
        {
            _controller.PlayUiClick();
            _ui.Close<PuzzleSettingsPopupView>();
        }
    }
}
