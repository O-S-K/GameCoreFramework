using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;
using UnityEngine;
using UnityEngine.UI;

namespace GameCore.Demo.FPSArena
{
    // =========================================================================
    // 2. PAUSE & SETTINGS MODAL VIEW + PRESENTER (IBackHandler)
    // =========================================================================
    public sealed class FpsPauseSettingsView : UIViewBase, IBackHandler
    {
        [SerializeField] private Slider _sensitivitySlider;
        [SerializeField] private Text _sensitivityValue;
        [SerializeField] private Slider _sfxSlider;
        [SerializeField] private Text _sfxValue;
        [SerializeField] private Slider _musicSlider;
        [SerializeField] private Text _musicValue;
        [SerializeField] private Button _resumeButton;
        [SerializeField] private Button _resetCareerButton;
        [SerializeField] private Button _quitButton;
        [SerializeField] private Text _careerSummaryText;

        public event Action ResumeClicked;
        public event Action ResetCareerClicked;
        public event Action QuitClicked;
        public event Action<float> SensitivityChanged;
        public event Action<float> SfxVolumeChanged;
        public event Action<float> MusicVolumeChanged;

        public void BuildProceduralLayout(Sprite panelSprite = null)
        {
            FpsUiBuilderUtil.EnsureStretchRoot(gameObject);
            var font = FpsUiBuilderUtil.GetBuiltinFont();

            var dim = FpsUiBuilderUtil.CreatePanel(transform, "Backdrop", Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, new Color(0.02f, 0.03f, 0.06f, 0.72f), null, raycastTarget: true);
            var card = FpsUiBuilderUtil.CreatePanel(dim.transform, "PauseCard", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(520f, 470f), new Color(0.09f, 0.12f, 0.17f, 0.96f), panelSprite, raycastTarget: true);

            FpsUiBuilderUtil.CreateLabel(card.transform, "Title", font, 28, TextAnchor.MiddleCenter, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -20f), new Vector2(0f, 40f), new Color(1f, 0.85f, 0.28f), "TACTICAL PAUSE & SETTINGS", FontStyle.Bold);
            _careerSummaryText = FpsUiBuilderUtil.CreateLabel(card.transform, "CareerSummary", font, 14, TextAnchor.MiddleCenter, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -64f), new Vector2(-32f, 28f), new Color(0.75f, 0.85f, 0.95f), "Career: 0K / 0D", FontStyle.Normal);

            _sensitivitySlider = FpsUiBuilderUtil.CreateLabeledSlider(card.transform, "SensSlider", font, "Mouse Sensitivity", new Vector2(0f, 92f), 0.4f, 5.0f, 2.0f, out _sensitivityValue);
            _sfxSlider = FpsUiBuilderUtil.CreateLabeledSlider(card.transform, "SfxSlider", font, "SFX Volume", new Vector2(0f, 36f), 0f, 1f, 0.85f, out _sfxValue);
            _musicSlider = FpsUiBuilderUtil.CreateLabeledSlider(card.transform, "MusicSlider", font, "Music Volume", new Vector2(0f, -20f), 0f, 1f, 0.45f, out _musicValue);

            _resumeButton = FpsUiBuilderUtil.CreateButton(card.transform, "BtnResume", font, "RESUME MATCH", new Vector2(0f, -92f), new Vector2(360f, 46f), new Color(0.16f, 0.62f, 0.38f, 1f), Color.white, out _, panelSprite, 19);
            _resetCareerButton = FpsUiBuilderUtil.CreateButton(card.transform, "BtnResetCareer", font, "RESET CAREER STATS", new Vector2(0f, -148f), new Vector2(360f, 40f), new Color(0.58f, 0.36f, 0.14f, 1f), Color.white, out _, panelSprite, 16);
            _quitButton = FpsUiBuilderUtil.CreateButton(card.transform, "BtnQuit", font, "RETURN / RESTART ROUND", new Vector2(0f, -198f), new Vector2(360f, 40f), new Color(0.56f, 0.18f, 0.22f, 1f), Color.white, out _, panelSprite, 16);
        }

        public void BindValues(FpsSettingsData settings, FpsCareerSaveData career)
        {
            if (_sensitivitySlider != null)
            {
                _sensitivitySlider.onValueChanged.RemoveAllListeners();
                _sensitivitySlider.SetValueWithoutNotify(settings.MouseSensitivity);
                _sensitivitySlider.onValueChanged.AddListener(v =>
                {
                    if (_sensitivityValue != null) _sensitivityValue.text = v.ToString("0.00");
                    SensitivityChanged?.Invoke(v);
                });
                if (_sensitivityValue != null) _sensitivityValue.text = settings.MouseSensitivity.ToString("0.00");
            }

            if (_sfxSlider != null)
            {
                _sfxSlider.onValueChanged.RemoveAllListeners();
                _sfxSlider.SetValueWithoutNotify(settings.SfxVol);
                _sfxSlider.onValueChanged.AddListener(v =>
                {
                    if (_sfxValue != null) _sfxValue.text = Mathf.RoundToInt(v * 100f) + "%";
                    SfxVolumeChanged?.Invoke(v);
                });
                if (_sfxValue != null) _sfxValue.text = Mathf.RoundToInt(settings.SfxVol * 100f) + "%";
            }

            if (_musicSlider != null)
            {
                _musicSlider.onValueChanged.RemoveAllListeners();
                _musicSlider.SetValueWithoutNotify(settings.MusicVol);
                _musicSlider.onValueChanged.AddListener(v =>
                {
                    if (_musicValue != null) _musicValue.text = Mathf.RoundToInt(v * 100f) + "%";
                    MusicVolumeChanged?.Invoke(v);
                });
                if (_musicValue != null) _musicValue.text = Mathf.RoundToInt(settings.MusicVol * 100f) + "%";
            }

            if (_resumeButton != null)
            {
                _resumeButton.onClick.RemoveAllListeners();
                _resumeButton.onClick.AddListener(() => ResumeClicked?.Invoke());
            }

            if (_resetCareerButton != null)
            {
                _resetCareerButton.onClick.RemoveAllListeners();
                _resetCareerButton.onClick.AddListener(() => ResetCareerClicked?.Invoke());
            }

            if (_quitButton != null)
            {
                _quitButton.onClick.RemoveAllListeners();
                _quitButton.onClick.AddListener(() => QuitClicked?.Invoke());
            }

            RenderCareer(career);
        }

        public void RenderCareer(FpsCareerSaveData career)
        {
            if (_careerSummaryText != null && career != null)
            {
                _careerSummaryText.text = $"Career: {career.TotalKills}K / {career.TotalDeaths}D | HS: {career.GetHeadshotPercent():0}% | Acc: {career.GetAccuracyPercent():0}% | Wins: {career.RoundsWon}";
            }
        }

        public bool HandleBack()
        {
            ResumeClicked?.Invoke();
            return true;
        }
    }
}
