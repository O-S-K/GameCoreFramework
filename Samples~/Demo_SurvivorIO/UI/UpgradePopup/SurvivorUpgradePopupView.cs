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
    public sealed class SurvivorUpgradePopupView : UIViewBase, IBackHandler
    {
        [SerializeField] private Button[] _buttons = new Button[3];
        [SerializeField] private Image[] _cardBanners = new Image[3];
        [SerializeField] private Text[] _cardBannerLabels = new Text[3];
        [SerializeField] private Text[] _cardLevelLabels = new Text[3];
        [SerializeField] private Text[] _buttonLabels = new Text[3];
        [SerializeField] private Button _rerollButton;
        [SerializeField] private Text _rerollLabel;

        public event Action<int> OnCardSelected;
        public event Action OnRerollClicked;

        private bool _listenersBound;

        private void Awake()
        {
            BindListeners();
        }

        private void BindListeners()
        {
            if (_listenersBound) return;
            bool boundAny = false;
            for (int i = 0; i < _buttons.Length; i++)
            {
                if (_buttons[i] == null) continue;
                int cardIdx = i;
                _buttons[i].onClick.AddListener(() => OnCardSelected?.Invoke(cardIdx));
                boundAny = true;
            }
            if (_rerollButton != null)
            {
                _rerollButton.onClick.AddListener(() => OnRerollClicked?.Invoke());
                boundAny = true;
            }
            if (boundAny) _listenersBound = true;
        }

        /// <summary>Consume Back/ESC so player cannot lose a Level-Up selection by accident.</summary>
        public bool HandleBack() => true;

        public void BuildProceduralLayout() => BuildProceduralLayout(null);

        public void BuildProceduralLayout(Sprite panelSprite)
        {
            SurvivorUiHelpers.EnsureStretchRect(gameObject);

            var bg = gameObject.GetComponent<Image>();
            if (bg == null) bg = gameObject.AddComponent<Image>();
            bg.color = new Color(0.03f, 0.05f, 0.09f, 0.80f);

            SurvivorUiHelpers.CreateLabel(transform, "Title", "LEVEL UP!  CHOOSE AN UPGRADE", 38, TextAnchor.MiddleCenter, new Color(1f, 0.88f, 0.24f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 225f), new Vector2(900f, 60f), FontStyle.Bold);

            _buttons = new Button[3];
            _cardBanners = new Image[3];
            _cardBannerLabels = new Text[3];
            _cardLevelLabels = new Text[3];
            _buttonLabels = new Text[3];

            for (int i = 0; i < 3; i++)
            {
                var cardImg = SurvivorUiHelpers.CreatePanel(transform, $"Card_{i}", new Color(0.11f, 0.16f, 0.25f, 0.98f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2((i - 1) * 320f, 0f), new Vector2(290f, 320f), panelSprite, raycast: true);
                var btn = cardImg.gameObject.AddComponent<Button>();

                var banner = SurvivorUiHelpers.CreatePanel(cardImg.transform, "Banner", new Color(0.20f, 0.62f, 0.94f, 1f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 44f), null, raycast: false);
                var bannerTxt = SurvivorUiHelpers.CreateLabel(banner.transform, "BannerLabel", "WEAPON", 16, TextAnchor.MiddleCenter, Color.white, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, FontStyle.Bold);

                var lvTxt = SurvivorUiHelpers.CreateLabel(cardImg.transform, "LevelPreview", "NEW -> LV 1", 18, TextAnchor.MiddleCenter, new Color(1f, 0.90f, 0.34f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -56f), new Vector2(-24f, 34f), FontStyle.Bold);
                var bodyTxt = SurvivorUiHelpers.CreateLabel(cardImg.transform, "Label", "Upgrade", 20, TextAnchor.MiddleCenter, Color.white, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), new Vector2(0f, -24f), new Vector2(-28f, -120f), FontStyle.Bold);

                _buttons[i] = btn;
                _cardBanners[i] = banner;
                _cardBannerLabels[i] = bannerTxt;
                _cardLevelLabels[i] = lvTxt;
                _buttonLabels[i] = bodyTxt;
            }

            _rerollButton = SurvivorUiHelpers.CreateButton(transform, "RerollBtn", "REROLL (2)", new Color(0.26f, 0.44f, 0.72f, 1f), Color.white, new Vector2(0.5f, 0.5f), new Vector2(0f, -215f), new Vector2(230f, 52f), out _rerollLabel, panelSprite, 20);

            BindListeners();
        }

        public void RenderChoices(List<UpgradeConfig> choices, SurvivorRunState state = null, int rerollsLeft = 0, bool canReroll = false)
        {
            for (int i = 0; i < 3; i++)
            {
                if (_buttons[i] == null) continue;
                if (choices != null && i < choices.Count)
                {
                    var cfg = choices[i];
                    int curLv = state != null ? state.GetUpgradeLevel(cfg.Id) : 0;
                    bool isEvo = cfg.IsEvolutionStep(curLv);

                    _buttons[i].gameObject.SetActive(true);
                    _buttons[i].interactable = true;

                    if (_cardBanners != null && i < _cardBanners.Length && _cardBanners[i] != null)
                        _cardBanners[i].color = isEvo ? new Color(0.95f, 0.72f, 0.12f, 1f) : cfg.AccentColor;

                    if (_cardBannerLabels != null && i < _cardBannerLabels.Length && _cardBannerLabels[i] != null)
                        _cardBannerLabels[i].text = isEvo ? "EVOLUTION!" : cfg.Category.ToString().ToUpperInvariant();

                    if (_cardLevelLabels != null && i < _cardLevelLabels.Length && _cardLevelLabels[i] != null)
                        _cardLevelLabels[i].text = cfg.GetLevelBadge(curLv);

                    if (_buttonLabels != null && i < _buttonLabels.Length && _buttonLabels[i] != null)
                        _buttonLabels[i].text = $"{cfg.GetDisplayTitle(curLv)}\n\n{cfg.GetDynamicDescription(curLv)}";
                }
                else
                {
                    _buttons[i].gameObject.SetActive(false);
                }
            }

            if (_rerollButton != null)
            {
                _rerollButton.gameObject.SetActive(canReroll);
                _rerollButton.interactable = canReroll && rerollsLeft > 0;
            }
            if (_rerollLabel != null)
                _rerollLabel.text = rerollsLeft > 0 ? $"REROLL ({rerollsLeft})" : "NO REROLLS LEFT";
        }
    }
}
