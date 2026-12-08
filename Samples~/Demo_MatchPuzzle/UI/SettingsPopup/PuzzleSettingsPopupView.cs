using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace GameCore.Demo.MatchPuzzle
{
    // ===========================
    // 4. PAUSE / SETTINGS POPUP (Audio Sliders + Reset Save + IBackHandler)
    // ===========================
    public sealed class PuzzleSettingsPopupView : UIViewBase, IBackHandler
    {
        [SerializeField] private Slider _musicSlider;
        [SerializeField] private Slider _sfxSlider;
        [SerializeField] private Text _musicValueText;
        [SerializeField] private Text _sfxValueText;
        [SerializeField] private Button _resetSaveBtn;
        [SerializeField] private Button _restartLevelBtn;
        [SerializeField] private Button _resumeBtn;

        public event Action<float> OnMusicVolumeChanged;
        public event Action<float> OnSfxVolumeChanged;
        public event Action OnResetSaveClicked;
        public event Action OnRestartLevelClicked;
        public event Action OnResumeClicked;

        private void Awake()
        {
            if (_musicSlider != null) _musicSlider.onValueChanged.AddListener(v => OnMusicVolumeChanged?.Invoke(v));
            if (_sfxSlider != null) _sfxSlider.onValueChanged.AddListener(v => OnSfxVolumeChanged?.Invoke(v));
            if (_resetSaveBtn != null) _resetSaveBtn.onClick.AddListener(() => OnResetSaveClicked?.Invoke());
            if (_restartLevelBtn != null) _restartLevelBtn.onClick.AddListener(() => OnRestartLevelClicked?.Invoke());
            if (_resumeBtn != null) _resumeBtn.onClick.AddListener(() => OnResumeClicked?.Invoke());
        }

        public bool HandleBack()
        {
            OnResumeClicked?.Invoke();
            return true;
        }

        public void RenderVolumes(float musicVol, float sfxVol)
        {
            if (_musicSlider != null) _musicSlider.SetValueWithoutNotify(musicVol);
            if (_sfxSlider != null) _sfxSlider.SetValueWithoutNotify(sfxVol);
            if (_musicValueText != null) _musicValueText.text = $"MUSIC VOLUME: {Mathf.RoundToInt(musicVol * 100f)}%";
            if (_sfxValueText != null) _sfxValueText.text = $"SFX VOLUME: {Mathf.RoundToInt(sfxVol * 100f)}%";
        }

        public void BuildProceduralLayout(Sprite panelSprite = null)
        {
            var rect = PuzzleUiHelper.EnsureRectTransform(gameObject);
            PuzzleUiHelper.StretchFull(rect);
            gameObject.AddComponent<Image>().color = new Color(0.02f, 0.04f, 0.08f, 0.80f);

            var panel = new GameObject("Panel");
            panel.transform.SetParent(transform, false);
            PuzzleUiHelper.ApplyPanelStyle(panel.AddComponent<Image>(), panelSprite, new Color(0.12f, 0.15f, 0.25f, 0.98f));
            var pr = PuzzleUiHelper.EnsureRectTransform(panel);
            pr.sizeDelta = new Vector2(680f, 640f);

            var font = PuzzleUiHelper.LoadFont();

            var title = PuzzleUiHelper.CreateText(panel.transform, "Title", font, 34, "PAUSE & SETTINGS", new Color(0.80f, 0.92f, 1f), TextAnchor.MiddleCenter, FontStyle.Bold);
            title.rectTransform.anchoredPosition = new Vector2(0f, 250f);
            title.rectTransform.sizeDelta = new Vector2(600f, 52f);

            _musicValueText = PuzzleUiHelper.CreateText(panel.transform, "MusicLabel", font, 22, "MUSIC VOLUME: 100%", Color.white, TextAnchor.MiddleLeft, FontStyle.Bold);
            _musicValueText.rectTransform.anchoredPosition = new Vector2(0f, 165f);
            _musicValueText.rectTransform.sizeDelta = new Vector2(520f, 34f);
            _musicSlider = CreateSimpleSlider(panel.transform, "MusicSlider", new Vector2(0f, 120f), new Vector2(520f, 32f), panelSprite);

            _sfxValueText = PuzzleUiHelper.CreateText(panel.transform, "SfxLabel", font, 22, "SFX VOLUME: 100%", Color.white, TextAnchor.MiddleLeft, FontStyle.Bold);
            _sfxValueText.rectTransform.anchoredPosition = new Vector2(0f, 55f);
            _sfxValueText.rectTransform.sizeDelta = new Vector2(520f, 34f);
            _sfxSlider = CreateSimpleSlider(panel.transform, "SfxSlider", new Vector2(0f, 10f), new Vector2(520f, 32f), panelSprite);

            _restartLevelBtn = PuzzleUiHelper.CreateStyledButton(
                panel.transform, "RestartBtn", font, "RESTART LEVEL", 22,
                new Vector2(0f, -84f), new Vector2(360f, 64f),
                new Color(0.24f, 0.52f, 0.84f, 1f), panelSprite, out _);

            _resetSaveBtn = PuzzleUiHelper.CreateStyledButton(
                panel.transform, "ResetSaveBtn", font, "RESET SAVE DATA", 22,
                new Vector2(0f, -162f), new Vector2(360f, 64f),
                new Color(0.78f, 0.24f, 0.28f, 1f), panelSprite, out _);

            _resumeBtn = PuzzleUiHelper.CreateStyledButton(
                panel.transform, "ResumeBtn", font, "RESUME", 24,
                new Vector2(0f, -244f), new Vector2(360f, 68f),
                new Color(0.24f, 0.74f, 0.42f, 1f), panelSprite, out _);
        }

        private static Slider CreateSimpleSlider(Transform parent, string name, Vector2 pos, Vector2 size, Sprite panelSprite)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = PuzzleUiHelper.EnsureRectTransform(go);
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;

            var bg = new GameObject("Background");
            bg.transform.SetParent(go.transform, false);
            PuzzleUiHelper.ApplyPanelStyle(bg.AddComponent<Image>(), panelSprite, new Color(0.06f, 0.08f, 0.14f, 1f));
            PuzzleUiHelper.StretchFull(PuzzleUiHelper.EnsureRectTransform(bg), 0f, 6f);

            var fillArea = new GameObject("Fill Area");
            fillArea.transform.SetParent(go.transform, false);
            PuzzleUiHelper.StretchFull(PuzzleUiHelper.EnsureRectTransform(fillArea), 8f, 6f);

            var fill = new GameObject("Fill");
            fill.transform.SetParent(fillArea.transform, false);
            var fillImg = fill.AddComponent<Image>();
            PuzzleUiHelper.ApplyPanelStyle(fillImg, panelSprite, new Color(0.26f, 0.76f, 0.96f, 1f));
            PuzzleUiHelper.StretchFull(PuzzleUiHelper.EnsureRectTransform(fill));

            var handleArea = new GameObject("Handle Slide Area");
            handleArea.transform.SetParent(go.transform, false);
            PuzzleUiHelper.StretchFull(PuzzleUiHelper.EnsureRectTransform(handleArea), 10f, 0f);

            var handle = new GameObject("Handle");
            handle.transform.SetParent(handleArea.transform, false);
            var handleImg = handle.AddComponent<Image>();
            PuzzleUiHelper.ApplyPanelStyle(handleImg, panelSprite, Color.white);
            var handleRt = PuzzleUiHelper.EnsureRectTransform(handle);
            handleRt.sizeDelta = new Vector2(28f, 36f);

            var slider = go.AddComponent<Slider>();
            slider.minValue = 0f;
            slider.maxValue = 1f;
            slider.value = 1f;
            slider.fillRect = fillImg.rectTransform;
            slider.handleRect = handleRt;
            slider.targetGraphic = handleImg;
            return slider;
        }
    }
}
