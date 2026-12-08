using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;
using UnityEngine;
using UnityEngine.UI;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorPauseTalentPopupView : UIViewBase, IBackHandler
    {
        [SerializeField] private Slider _musicSlider;
        [SerializeField] private Slider _sfxSlider;
        [SerializeField] private Slider _uiSlider;
        [SerializeField] private Button _resumeButton;
        [SerializeField] private Button _restartButton;

        [SerializeField] private Text _goldHeaderText;
        [SerializeField] private Text[] _talentInfoLabels = new Text[4];
        [SerializeField] private Button[] _talentBuyButtons = new Button[4];
        [SerializeField] private Text[] _talentBuyLabels = new Text[4];

        public event Action OnResumeClicked;
        public event Action OnRestartClicked;
        public event Action<float> OnMusicVolumeChanged;
        public event Action<float> OnSfxVolumeChanged;
        public event Action<float> OnUiVolumeChanged;
        public event Action<int> OnBuyTalentClicked;

        private bool _listenersBound;

        private void Awake() => BindListeners();

        private void BindListeners()
        {
            if (_listenersBound) return;
            bool boundAny = false;
            if (_resumeButton != null) { _resumeButton.onClick.AddListener(() => OnResumeClicked?.Invoke()); boundAny = true; }
            if (_restartButton != null) { _restartButton.onClick.AddListener(() => OnRestartClicked?.Invoke()); boundAny = true; }
            if (_musicSlider != null) { _musicSlider.onValueChanged.AddListener(v => OnMusicVolumeChanged?.Invoke(v)); boundAny = true; }
            if (_sfxSlider != null) { _sfxSlider.onValueChanged.AddListener(v => OnSfxVolumeChanged?.Invoke(v)); boundAny = true; }
            if (_uiSlider != null) { _uiSlider.onValueChanged.AddListener(v => OnUiVolumeChanged?.Invoke(v)); boundAny = true; }

            for (int i = 0; i < _talentBuyButtons.Length; i++)
            {
                if (_talentBuyButtons[i] == null) continue;
                int idx = i;
                _talentBuyButtons[i].onClick.AddListener(() => OnBuyTalentClicked?.Invoke(idx));
                boundAny = true;
            }

            if (boundAny) _listenersBound = true;
        }

        public bool HandleBack()
        {
            OnResumeClicked?.Invoke();
            return true;
        }

        public void BuildProceduralLayout() => BuildProceduralLayout(null);

        public void BuildProceduralLayout(Sprite panelSprite)
        {
            SurvivorUiHelpers.EnsureStretchRect(gameObject);
            var dim = gameObject.GetComponent<Image>();
            if (dim == null) dim = gameObject.AddComponent<Image>();
            dim.color = new Color(0.02f, 0.04f, 0.08f, 0.82f);

            var modal = SurvivorUiHelpers.CreatePanel(transform, "PauseModal", new Color(0.10f, 0.14f, 0.22f, 0.98f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(940f, 540f), panelSprite, raycast: true);

            // Left Column: Pause + Audio Sliders
            var left = SurvivorUiHelpers.CreatePanel(modal.transform, "PauseColumn", new Color(0.07f, 0.10f, 0.16f, 0.92f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(24f, 0f), new Vector2(360f, 492f), panelSprite, raycast: false);
            SurvivorUiHelpers.CreateLabel(left.transform, "Title", "PAUSED & AUDIO", 26, TextAnchor.MiddleCenter, new Color(0.45f, 0.86f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -20f), new Vector2(320f, 40f), FontStyle.Bold);

            SurvivorUiHelpers.CreateLabel(left.transform, "MusicLbl", "MUSIC VOLUME", 15, TextAnchor.MiddleLeft, Color.white, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 130f), new Vector2(280f, 26f), FontStyle.Bold);
            _musicSlider = SurvivorUiHelpers.CreateSlider(left.transform, "MusicSlider", new Vector2(0f, 96f), new Vector2(280f, 22f), new Color(0.24f, 0.72f, 0.98f));

            SurvivorUiHelpers.CreateLabel(left.transform, "SfxLbl", "SFX VOLUME", 15, TextAnchor.MiddleLeft, Color.white, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 48f), new Vector2(280f, 26f), FontStyle.Bold);
            _sfxSlider = SurvivorUiHelpers.CreateSlider(left.transform, "SfxSlider", new Vector2(0f, 14f), new Vector2(280f, 22f), new Color(0.96f, 0.60f, 0.18f));

            SurvivorUiHelpers.CreateLabel(left.transform, "UiLbl", "UI VOLUME", 15, TextAnchor.MiddleLeft, Color.white, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -34f), new Vector2(280f, 26f), FontStyle.Bold);
            _uiSlider = SurvivorUiHelpers.CreateSlider(left.transform, "UiSlider", new Vector2(0f, -68f), new Vector2(280f, 22f), new Color(0.38f, 0.88f, 0.48f));

            _resumeButton = SurvivorUiHelpers.CreateButton(left.transform, "ResumeBtn", "RESUME (ESC)", new Color(0.20f, 0.72f, 0.36f, 1f), Color.white, new Vector2(0.5f, 0f), new Vector2(0f, 96f), new Vector2(280f, 48f), out _, panelSprite, 20);
            _restartButton = SurvivorUiHelpers.CreateButton(left.transform, "RestartBtn", "RESTART RUN", new Color(0.76f, 0.24f, 0.24f, 1f), Color.white, new Vector2(0.5f, 0f), new Vector2(0f, 36f), new Vector2(280f, 44f), out _, panelSprite, 18);

            // Right Column: Permanent Meta Talent Shop
            var right = SurvivorUiHelpers.CreatePanel(modal.transform, "TalentColumn", new Color(0.07f, 0.10f, 0.16f, 0.92f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-24f, 0f), new Vector2(512f, 492f), panelSprite, raycast: false);
            SurvivorUiHelpers.CreateLabel(right.transform, "ShopTitle", "META TALENT SHOP (PERSISTENT)", 24, TextAnchor.MiddleLeft, new Color(1f, 0.84f, 0.22f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(20f, -20f), new Vector2(-40f, 36f), FontStyle.Bold);
            _goldHeaderText = SurvivorUiHelpers.CreateLabel(right.transform, "GoldHeader", "TOTAL GOLD: 0 G", 20, TextAnchor.MiddleLeft, Color.white, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(20f, -58f), new Vector2(-40f, 30f), FontStyle.Bold);

            _talentInfoLabels = new Text[4];
            _talentBuyButtons = new Button[4];
            _talentBuyLabels = new Text[4];

            for (int i = 0; i < 4; i++)
            {
                var row = SurvivorUiHelpers.CreatePanel(right.transform, $"TalentRow_{i}", new Color(0.14f, 0.19f, 0.28f, 0.96f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -106f - i * 92f), new Vector2(472f, 78f), panelSprite, raycast: false);
                _talentInfoLabels[i] = SurvivorUiHelpers.CreateLabel(row.transform, "Info", "TALENT", 16, TextAnchor.MiddleLeft, Color.white, new Vector2(0f, 0f), new Vector2(0.66f, 1f), new Vector2(0f, 0.5f), new Vector2(14f, 0f), new Vector2(-14f, 0f), FontStyle.Bold);
                _talentBuyButtons[i] = SurvivorUiHelpers.CreateButton(row.transform, "BuyBtn", "BUY", new Color(0.90f, 0.66f, 0.14f, 1f), Color.black, new Vector2(1f, 0.5f), new Vector2(-82f, 0f), new Vector2(140f, 48f), out _talentBuyLabels[i], panelSprite, 16);
            }

            BindListeners();
        }

        public void SetVolumes(float music, float sfx, float ui)
        {
            if (_musicSlider != null) _musicSlider.SetValueWithoutNotify(music);
            if (_sfxSlider != null) _sfxSlider.SetValueWithoutNotify(sfx);
            if (_uiSlider != null) _uiSlider.SetValueWithoutNotify(ui);
        }

        public void RenderTalents(SurvivorMetaSaveData meta)
        {
            if (meta == null) return;
            if (_goldHeaderText != null) _goldHeaderText.text = $"TOTAL GOLD:  {meta.TotalGold} G   (BEST KILLS: {meta.BestKills})";

            RenderTalentRow(0, "ATK POWER", "+10% Global Damage / Lv", meta.TalentAtkLevel, 50, meta.TotalGold);
            RenderTalentRow(1, "VITALITY", "+20 Max HP / Lv", meta.TalentHpLevel, 45, meta.TotalGold);
            RenderTalentRow(2, "AGILITY", "+5% Move Speed / Lv", meta.TalentSpeedLevel, 50, meta.TotalGold);
            RenderTalentRow(3, "MAGNETISM", "+15% Pickup Radius / Lv", meta.TalentMagnetLevel, 40, meta.TotalGold);
        }

        private void RenderTalentRow(int index, string title, string desc, int level, int baseCost, int gold)
        {
            if (_talentInfoLabels == null || index >= _talentInfoLabels.Length) return;
            bool maxed = level >= SurvivorMetaSaveData.MaxTalentLevel;
            int cost = SurvivorMetaSaveData.GetTalentCost(level, baseCost);

            if (_talentInfoLabels[index] != null)
                _talentInfoLabels[index].text = $"{title}  [LV {level}/{SurvivorMetaSaveData.MaxTalentLevel}]\n{desc}";

            if (_talentBuyButtons[index] != null)
                _talentBuyButtons[index].interactable = !maxed && gold >= cost;

            if (_talentBuyLabels[index] != null)
                _talentBuyLabels[index].text = maxed ? "MAXED" : $"BUY {cost} G";
        }
    }
}
