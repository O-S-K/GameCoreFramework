using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.UI;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorPauseTalentModel
    {
        public readonly Action OnResume;
        public readonly Action OnRestart;

        public SurvivorPauseTalentModel(Action onResume, Action onRestart)
        {
            OnResume = onResume;
            OnRestart = onRestart;
        }
    }

    public sealed class SurvivorPauseTalentPopupPresenter : UIPresenterBase<SurvivorPauseTalentPopupView, SurvivorPauseTalentModel>
    {
        private readonly SurvivorRunState _state;
        private readonly IAudioService _audio;
        private readonly IAutoSaveService _autoSave;
        private SurvivorPauseTalentModel _model;

        public SurvivorPauseTalentPopupPresenter(SurvivorRunState state, IAudioService audio, IAutoSaveService autoSave)
        {
            _state = state;
            _audio = audio;
            _autoSave = autoSave;
        }

        protected override UniTask OnOpenAsync(SurvivorPauseTalentModel model, CancellationToken ct)
        {
            _model = model;
            View.SetVolumes(
                _audio.GetChannelVolume(AudioChannel.Music),
                _audio.GetChannelVolume(AudioChannel.Sfx),
                _audio.GetChannelVolume(AudioChannel.Ui));
            View.RenderTalents(_state.MetaSave);

            View.OnResumeClicked += HandleResume;
            View.OnRestartClicked += HandleRestart;
            View.OnMusicVolumeChanged += HandleMusicVolume;
            View.OnSfxVolumeChanged += HandleSfxVolume;
            View.OnUiVolumeChanged += HandleUiVolume;
            View.OnBuyTalentClicked += HandleBuyTalent;
            return UniTask.CompletedTask;
        }

        protected override void OnClose()
        {
            if (View == null) return;
            View.OnResumeClicked -= HandleResume;
            View.OnRestartClicked -= HandleRestart;
            View.OnMusicVolumeChanged -= HandleMusicVolume;
            View.OnSfxVolumeChanged -= HandleSfxVolume;
            View.OnUiVolumeChanged -= HandleUiVolume;
            View.OnBuyTalentClicked -= HandleBuyTalent;
        }

        private void HandleResume() => _model?.OnResume?.Invoke();
        private void HandleRestart() => _model?.OnRestart?.Invoke();
        private void HandleMusicVolume(float v) => _audio.SetChannelVolume(AudioChannel.Music, v);
        private void HandleSfxVolume(float v) => _audio.SetChannelVolume(AudioChannel.Sfx, v);
        private void HandleUiVolume(float v) => _audio.SetChannelVolume(AudioChannel.Ui, v);

        private void HandleBuyTalent(int index)
        {
            var meta = _state.MetaSave;
            if (meta == null) return;

            int baseCost = index switch { 0 => 50, 1 => 45, 2 => 50, _ => 40 };
            int curLv = index switch
            {
                0 => meta.TalentAtkLevel,
                1 => meta.TalentHpLevel,
                2 => meta.TalentSpeedLevel,
                _ => meta.TalentMagnetLevel
            };

            if (curLv >= SurvivorMetaSaveData.MaxTalentLevel) return;
            int cost = SurvivorMetaSaveData.GetTalentCost(curLv, baseCost);
            if (meta.TotalGold < cost) return;

            meta.TotalGold -= cost;
            switch (index)
            {
                case 0: meta.TalentAtkLevel++; break;
                case 1: meta.TalentHpLevel++; break;
                case 2: meta.TalentSpeedLevel++; break;
                case 3: meta.TalentMagnetLevel++; break;
            }

            _state.ApplyMetaTalents();
            _autoSave.MarkDirty("survivor_meta", () => _state.MetaSave, StorageOptions.Secure("Survivor_Meta", compress: true), debounceSeconds: 0.25f);
            _autoSave.FlushAllAsync().Forget();
            _audio.Play("sfx_surv_levelup");
            View.RenderTalents(meta);
        }
    }
}
