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
    // ===========================
    // 1. SURVIVOR HUD VIEW & PRESENTER (UILayer.Screen)
    // ===========================
    public sealed class SurvivorHudView : UIViewBase, IUIView
    {
        UILayer IUIView.Layer => UILayer.Screen;

        [SerializeField] private Image _xpFillBar;
        [SerializeField] private Text _levelBadgeText;
        [SerializeField] private Text _xpDetailText;
        [SerializeField] private Text _timerText;
        [SerializeField] private Text _waveText;
        [SerializeField] private Text _killsGoldText;
        [SerializeField] private Text _bottomHintText;

        [SerializeField] private GameObject _bossBarRoot;
        [SerializeField] private Text _bossNameText;
        [SerializeField] private Image _bossHpFill;
        [SerializeField] private Text _bossHpText;

        [SerializeField] private Image[] _weaponSlotBgs = new Image[4];
        [SerializeField] private Text[] _weaponSlotLabels = new Text[4];
        [SerializeField] private Text _passiveSummaryText;

        [SerializeField] private RectTransform _heroHpBarRoot;
        [SerializeField] private Image _heroHpFill;
        [SerializeField] private Text _heroHpLabel;

        [SerializeField] private Button _pauseButton;
        [SerializeField] private Button _talentShopButton;
        [SerializeField] private RectTransform _damageNumberContainer;

        public event Action OnPauseClicked;
        public event Action OnTalentShopClicked;

        public RectTransform DamageNumberContainer => _damageNumberContainer;

        private bool _listenersBound;
        private int _lastHp = int.MinValue, _lastMaxHp = int.MinValue;
        private int _lastLevel = int.MinValue, _lastXp = int.MinValue, _lastXpNext = int.MinValue;
        private int _lastKills = int.MinValue, _lastWave = int.MinValue, _lastBestKills = int.MinValue, _lastGold = int.MinValue;
        private bool _lastBossActive;
        private string _lastBossName;
        private int _lastBossHp = int.MinValue, _lastBossMaxHp = int.MinValue;
        private Vector2 _lastHeroBarScreenPos = new Vector2(-99999f, -99999f);

        private void Awake()
        {
            BindListeners();
            EnsureDynamicSubCanvases();
        }

        private void EnsureDynamicSubCanvases()
        {
            // Uses GameCoreFramework's UIViewBase.IsolateDynamicContainer to isolate moving/fading elements
            IsolateDynamicContainer(_damageNumberContainer);
            IsolateDynamicContainer(_heroHpBarRoot);
        }

        private void BindListeners()
        {
            if (_listenersBound) return;
            if (_pauseButton != null)
            {
                _pauseButton.onClick.AddListener(() => OnPauseClicked?.Invoke());
                _listenersBound = true;
            }
            if (_talentShopButton != null)
            {
                _talentShopButton.onClick.AddListener(() => OnTalentShopClicked?.Invoke());
                _listenersBound = true;
            }
        }

        public void BuildProceduralLayout() => BuildProceduralLayout(null);

        public void BuildProceduralLayout(Sprite panelSprite)
        {
            SurvivorUiHelpers.EnsureStretchRect(gameObject);
            Sprite fillSprite = panelSprite != null ? panelSprite : SurvivorUiHelpers.GetFillSprite();

            // Floating Damage Numbers container (behind HUD controls, zero raycast)
            var dmgGo = new GameObject("DamageNumbersContainer");
            dmgGo.transform.SetParent(transform, false);
            _damageNumberContainer = SurvivorUiHelpers.EnsureStretchRect(dmgGo);

            // Player World-Aligned HP Bar (moves over Hero every LateTick)
            var heroBarBg = SurvivorUiHelpers.CreatePanel(transform, "HeroWorldHpBar", new Color(0.06f, 0.08f, 0.11f, 0.85f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(106f, 16f), null, raycast: false);
            _heroHpBarRoot = heroBarBg.rectTransform;
            _heroHpFill = SurvivorUiHelpers.CreatePanel(heroBarBg.transform, "Fill", new Color(0.24f, 0.90f, 0.36f, 1f), Vector2.zero, Vector2.one, new Vector2(0f, 0.5f), Vector2.zero, new Vector2(-4f, -4f), null, raycast: false);
            _heroHpFill.sprite = fillSprite;
            _heroHpFill.type = Image.Type.Filled;
            _heroHpFill.fillMethod = Image.FillMethod.Horizontal;
            _heroHpLabel = SurvivorUiHelpers.CreateLabel(heroBarBg.transform, "HpTxt", "100/100", 11, TextAnchor.MiddleCenter, Color.white, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, FontStyle.Bold);

            // Top XP Progress Bar (full width top edge)
            var xpBg = SurvivorUiHelpers.CreatePanel(transform, "TopXpBarBg", new Color(0.08f, 0.10f, 0.15f, 0.92f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 28f), null, raycast: false);
            _xpFillBar = SurvivorUiHelpers.CreatePanel(xpBg.transform, "XpFill", new Color(0.18f, 0.80f, 0.98f, 1f), Vector2.zero, Vector2.one, new Vector2(0f, 0.5f), Vector2.zero, new Vector2(-4f, -6f), null, raycast: false);
            _xpFillBar.sprite = fillSprite;
            _xpFillBar.type = Image.Type.Filled;
            _xpFillBar.fillMethod = Image.FillMethod.Horizontal;
            _xpFillBar.fillAmount = 0f;

            _xpDetailText = SurvivorUiHelpers.CreateLabel(xpBg.transform, "XpDetail", "XP 0 / 6", 15, TextAnchor.MiddleCenter, Color.white, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, FontStyle.Bold);

            // Level Badge (Top Left below XP bar)
            var lvPanel = SurvivorUiHelpers.CreatePanel(transform, "LevelBadge", new Color(0.14f, 0.22f, 0.36f, 0.92f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(18f, -38f), new Vector2(138f, 48f), panelSprite, raycast: false);
            _levelBadgeText = SurvivorUiHelpers.CreateLabel(lvPanel.transform, "LevelText", "LV. 1", 24, TextAnchor.MiddleCenter, new Color(1f, 0.88f, 0.26f), Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, FontStyle.Bold);

            // Top Center Wave Timer & Wave Counter
            var timerPanel = SurvivorUiHelpers.CreatePanel(transform, "TimerPanel", new Color(0.08f, 0.11f, 0.16f, 0.86f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -36f), new Vector2(230f, 64f), panelSprite, raycast: false);
            _timerText = SurvivorUiHelpers.CreateLabel(timerPanel.transform, "TimerText", "00:00", 28, TextAnchor.UpperCenter, Color.white, Vector2.zero, Vector2.one, new Vector2(0.5f, 1f), new Vector2(0f, -4f), Vector2.zero, FontStyle.Bold);
            _waveText = SurvivorUiHelpers.CreateLabel(timerPanel.transform, "WaveText", "WAVE 1", 15, TextAnchor.LowerCenter, new Color(0.45f, 0.86f, 1f), Vector2.zero, Vector2.one, new Vector2(0.5f, 0f), new Vector2(0f, 6f), Vector2.zero, FontStyle.Bold);

            // Dynamic Boss HP Bar (hidden until Boss spawns)
            var bossPanel = SurvivorUiHelpers.CreatePanel(transform, "BossHpBar", new Color(0.18f, 0.04f, 0.08f, 0.94f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -110f), new Vector2(560f, 54f), panelSprite, raycast: false);
            _bossBarRoot = bossPanel.gameObject;
            _bossNameText = SurvivorUiHelpers.CreateLabel(bossPanel.transform, "BossName", "IRON BEHEMOTH", 16, TextAnchor.UpperCenter, new Color(1f, 0.78f, 0.82f), Vector2.zero, Vector2.one, new Vector2(0.5f, 1f), new Vector2(0f, -3f), Vector2.zero, FontStyle.Bold);
            var bossFillBg = SurvivorUiHelpers.CreatePanel(bossPanel.transform, "FillBg", new Color(0.08f, 0.02f, 0.04f, 1f), new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 8f), new Vector2(-20f, 22f), null, raycast: false);
            _bossHpFill = SurvivorUiHelpers.CreatePanel(bossFillBg.transform, "Fill", new Color(0.92f, 0.16f, 0.24f, 1f), Vector2.zero, Vector2.one, new Vector2(0f, 0.5f), Vector2.zero, new Vector2(-4f, -4f), null, raycast: false);
            _bossHpFill.sprite = fillSprite;
            _bossHpFill.type = Image.Type.Filled;
            _bossHpFill.fillMethod = Image.FillMethod.Horizontal;
            _bossHpText = SurvivorUiHelpers.CreateLabel(bossFillBg.transform, "BossHpTxt", "500 / 500", 13, TextAnchor.MiddleCenter, Color.white, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, FontStyle.Bold);
            _bossBarRoot.SetActive(false);

            // Top Right Stats + Talent Shop + Pause Buttons
            var statsPanel = SurvivorUiHelpers.CreatePanel(transform, "StatsPanel", new Color(0.08f, 0.11f, 0.16f, 0.86f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-248f, -38f), new Vector2(310f, 48f), panelSprite, raycast: false);
            _killsGoldText = SurvivorUiHelpers.CreateLabel(statsPanel.transform, "StatsText", "KILLS: 0  |  GOLD: 0", 17, TextAnchor.MiddleCenter, Color.white, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, FontStyle.Bold);

            _talentShopButton = SurvivorUiHelpers.CreateButton(transform, "TalentShopBtn", "TALENTS", new Color(0.76f, 0.54f, 0.12f, 0.96f), Color.white, new Vector2(1f, 1f), new Vector2(-174f, -62f), new Vector2(124f, 44f), out _, panelSprite, 16);
            _pauseButton = SurvivorUiHelpers.CreateButton(transform, "PauseBtn", "PAUSE", new Color(0.22f, 0.30f, 0.44f, 0.96f), Color.white, new Vector2(1f, 1f), new Vector2(-56f, -62f), new Vector2(96f, 44f), out _, panelSprite, 16);

            // Bottom-Left Equipped Weapons Bar (4 slots: Kunai, Saw, Zap, Fire)
            var weaponBar = SurvivorUiHelpers.CreatePanel(transform, "EquippedWeaponsBar", new Color(0.08f, 0.11f, 0.16f, 0.86f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(18f, 18f), new Vector2(448f, 102f), panelSprite, raycast: false);
            _weaponSlotBgs = new Image[4];
            _weaponSlotLabels = new Text[4];
            string[] names = { "KUNAI", "SAW", "ZAP", "FIRE" };
            for (int i = 0; i < 4; i++)
            {
                var slotBg = SurvivorUiHelpers.CreatePanel(weaponBar.transform, $"WeaponSlot_{i}", new Color(0.14f, 0.18f, 0.25f, 0.95f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(10f + i * 108f, -10f), new Vector2(100f, 56f), panelSprite, raycast: false);
                var lbl = SurvivorUiHelpers.CreateLabel(slotBg.transform, "Label", $"{names[i]}\n--", 14, TextAnchor.MiddleCenter, Color.white, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, FontStyle.Bold);
                _weaponSlotBgs[i] = slotBg;
                _weaponSlotLabels[i] = lbl;
            }
            _passiveSummaryText = SurvivorUiHelpers.CreateLabel(weaponBar.transform, "PassivesText", "PASSIVES: SPD 0 | HP 0 | MAG 0 | ATK 0", 13, TextAnchor.MiddleLeft, new Color(0.76f, 0.84f, 0.94f), new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(10f, 8f), new Vector2(-20f, 24f), FontStyle.Bold);

            // Bottom Hint
            _bottomHintText = SurvivorUiHelpers.CreateLabel(transform, "HintText", "WASD / Arrows Move  |  Auto-Weapons Active  |  ESC / P Pause & Talent Shop", 15, TextAnchor.LowerRight, new Color(1f, 0.94f, 0.58f, 0.92f), new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-18f, 16f), new Vector2(720f, 30f), FontStyle.Bold);

            BindListeners();
            EnsureDynamicSubCanvases();
        }

        /// <summary>Backward-compatible summary render method with per-field dirty checks (0 redundant UI rebuilds).</summary>
        public void RenderHud(int hp, int maxHp, int level, int xp, int xpNext, int kills, int wave, int bestKills, int gold)
        {
            if (level != _lastLevel)
            {
                _lastLevel = level;
                if (_levelBadgeText != null) _levelBadgeText.text = $"LV. {level}";
            }

            if (xp != _lastXp || xpNext != _lastXpNext || hp != _lastHp || maxHp != _lastMaxHp)
            {
                if (_xpDetailText != null) _xpDetailText.text = $"XP {xp} / {xpNext}   (HP {hp}/{maxHp})";
                if (xp != _lastXp || xpNext != _lastXpNext)
                {
                    if (_xpFillBar != null) _xpFillBar.fillAmount = xpNext > 0 ? Mathf.Clamp01((float)xp / xpNext) : 0f;
                    _lastXp = xp;
                    _lastXpNext = xpNext;
                }
            }

            if (wave != _lastWave)
            {
                _lastWave = wave;
                if (_waveText != null) _waveText.text = $"WAVE {wave}";
            }

            if (kills != _lastKills || gold != _lastGold || bestKills != _lastBestKills)
            {
                _lastKills = kills;
                _lastGold = gold;
                _lastBestKills = bestKills;
                if (_killsGoldText != null) _killsGoldText.text = $"KILLS: {kills}  |  GOLD: {gold}  |  BEST: {bestKills}";
            }

            if (hp != _lastHp || maxHp != _lastMaxHp)
            {
                _lastHp = hp;
                _lastMaxHp = maxHp;
                if (_heroHpFill != null)
                {
                    float ratio = maxHp > 0 ? Mathf.Clamp01((float)hp / maxHp) : 0f;
                    _heroHpFill.fillAmount = ratio;
                    _heroHpFill.color = ratio > 0.5f ? new Color(0.24f, 0.90f, 0.36f) : (ratio > 0.25f ? new Color(0.98f, 0.78f, 0.16f) : new Color(0.96f, 0.22f, 0.22f));
                }
                if (_heroHpLabel != null) _heroHpLabel.text = $"{hp}/{maxHp}";
            }
        }

        public void RenderTimer(float elapsedSeconds)
        {
            if (_timerText != null) _timerText.text = SurvivorUiHelpers.FormatTime(elapsedSeconds);
        }

        public void RenderBoss(bool active, string bossName, int hp, int maxHp)
        {
            if (_bossBarRoot == null) return;
            if (active != _lastBossActive || _bossBarRoot.activeSelf != active)
            {
                _lastBossActive = active;
                _bossBarRoot.SetActive(active);
            }
            if (!active) return;

            string safeName = string.IsNullOrEmpty(bossName) ? "BOSS" : bossName;
            if (safeName != _lastBossName)
            {
                _lastBossName = safeName;
                if (_bossNameText != null) _bossNameText.text = safeName;
            }
            if (hp != _lastBossHp || maxHp != _lastBossMaxHp)
            {
                _lastBossHp = hp;
                _lastBossMaxHp = maxHp;
                if (_bossHpFill != null) _bossHpFill.fillAmount = maxHp > 0 ? Mathf.Clamp01((float)hp / maxHp) : 0f;
                if (_bossHpText != null) _bossHpText.text = $"{Mathf.Max(0, hp)} / {Mathf.Max(1, maxHp)}";
            }
        }

        public void RenderWeapons(SurvivorRunState state)
        {
            if (state == null || _weaponSlotLabels == null || _weaponSlotLabels.Length < 4) return;

            string[] ids =
            {
                UpgradeConfigRepository.WeaponKunai,
                UpgradeConfigRepository.WeaponSawblades,
                UpgradeConfigRepository.WeaponLightning,
                UpgradeConfigRepository.WeaponFireball
            };
            string[] names = { "KUNAI", "SAW", "ZAP", "FIRE" };
            Color[] colors =
            {
                new Color(0.16f, 0.52f, 0.76f, 0.96f),
                new Color(0.76f, 0.42f, 0.12f, 0.96f),
                new Color(0.18f, 0.60f, 0.76f, 0.96f),
                new Color(0.78f, 0.22f, 0.16f, 0.96f)
            };

            for (int i = 0; i < 4; i++)
            {
                int lv = state.GetWeaponLevel(ids[i]);
                if (_weaponSlotLabels[i] != null)
                {
                    string badge = lv <= 0 ? "LOCKED" : (lv >= 6 ? "EVO!" : $"LV {lv}");
                    _weaponSlotLabels[i].text = $"{names[i]}\n{badge}";
                    _weaponSlotLabels[i].color = lv >= 6 ? new Color(1f, 0.92f, 0.25f) : (lv > 0 ? Color.white : new Color(0.55f, 0.60f, 0.66f));
                }
                if (_weaponSlotBgs != null && i < _weaponSlotBgs.Length && _weaponSlotBgs[i] != null)
                {
                    _weaponSlotBgs[i].color = lv >= 6
                        ? new Color(0.68f, 0.50f, 0.08f, 0.98f)
                        : (lv > 0 ? colors[i] : new Color(0.13f, 0.15f, 0.20f, 0.85f));
                }
            }

            if (_passiveSummaryText != null)
            {
                int spd = state.GetUpgradeLevel(UpgradeConfigRepository.PassiveSwiftBoots);
                int vit = state.GetUpgradeLevel(UpgradeConfigRepository.PassiveVitality);
                int mag = state.GetUpgradeLevel(UpgradeConfigRepository.PassiveMagnet);
                int atk = state.GetUpgradeLevel(UpgradeConfigRepository.PassivePowerCore);
                _passiveSummaryText.text = $"PASSIVES:  SPD Lv.{spd}  |  HP Lv.{vit}  |  MAG Lv.{mag}  |  ATK Lv.{atk}";
            }
        }

        public void UpdateHeroWorldHpBar(Camera cam, Transform hero)
        {
            if (_heroHpBarRoot == null || cam == null || hero == null) return;
            Vector3 screenPos = cam.WorldToScreenPoint(hero.position + new Vector3(0f, 2.0f, 0f));
            bool visible = screenPos.z > 0.1f;
            if (_heroHpBarRoot.gameObject.activeSelf != visible)
                _heroHpBarRoot.gameObject.SetActive(visible);
            if (visible)
            {
                float dx = screenPos.x - _lastHeroBarScreenPos.x;
                float dy = screenPos.y - _lastHeroBarScreenPos.y;
                if (dx * dx + dy * dy > 0.25f)
                {
                    _lastHeroBarScreenPos = new Vector2(screenPos.x, screenPos.y);
                    _heroHpBarRoot.position = new Vector3(screenPos.x, screenPos.y, 0f);
                }
            }
        }
    }
}
