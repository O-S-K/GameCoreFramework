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
    // 1. TACTICAL FPS HUD VIEW + PRESENTER
    // =========================================================================
    public sealed class FpsHudView : UIViewBase
    {
        [SerializeField] private Text _scoreHeaderText;
        [SerializeField] private Text _bannerText;
        [SerializeField] private Text _hpText;
        [SerializeField] private Text _armorText;
        [SerializeField] private Text _creditsText;
        [SerializeField] private Image _hpFillBar;
        [SerializeField] private Image _armorFillBar;
        [SerializeField] private Text _weaponNameText;
        [SerializeField] private Text _ammoText;
        [SerializeField] private GameObject _reloadBarRoot;
        [SerializeField] private Image _reloadFillBar;
        [SerializeField] private Text _killFeedText;
        [SerializeField] private RectTransform _crosshairTop;
        [SerializeField] private RectTransform _crosshairBottom;
        [SerializeField] private RectTransform _crosshairLeft;
        [SerializeField] private RectTransform _crosshairRight;
        [SerializeField] private RectTransform _hitmarkerRoot;
        [SerializeField] private Image _hitmarkerBarA;
        [SerializeField] private Image _hitmarkerBarB;
        [SerializeField] private Image _damageVignette;
        [SerializeField] private Image[] _weaponSlotBgs;
        [SerializeField] private Text[] _weaponSlotLabels;
        [SerializeField] private RectTransform _radarPlayerArrow;
        [SerializeField] private RectTransform[] _radarBotDots;

        private readonly StringBuilder _sb = new(256);

        public void BuildProceduralLayout(Sprite panelSprite = null)
        {
            FpsUiBuilderUtil.EnsureStretchRoot(gameObject);
            var font = FpsUiBuilderUtil.GetBuiltinFont();

            // 1. Full-screen Red Damage Vignette Overlay
            var vigGo = new GameObject("DamageVignette");
            vigGo.transform.SetParent(transform, false);
            _damageVignette = vigGo.AddComponent<Image>();
            _damageVignette.color = new Color(0.85f, 0.08f, 0.08f, 0f);
            _damageVignette.raycastTarget = false;
            var vigRect = vigGo.GetComponent<RectTransform>();
            vigRect.anchorMin = Vector2.zero;
            vigRect.anchorMax = Vector2.one;
            vigRect.offsetMin = Vector2.zero;
            vigRect.offsetMax = Vector2.zero;

            // 2. Dynamic 4-Arm Crosshair + Center Dot
            var chRoot = new GameObject("CrosshairRoot");
            chRoot.transform.SetParent(transform, false);
            var chRect = chRoot.AddComponent<RectTransform>();
            chRect.anchorMin = new Vector2(0.5f, 0.5f);
            chRect.anchorMax = new Vector2(0.5f, 0.5f);
            chRect.sizeDelta = Vector2.zero;

            Color chCol = new Color(0.22f, 1f, 0.55f, 0.92f);
            FpsUiBuilderUtil.CreatePanel(chRoot.transform, "CenterDot", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(3f, 3f), chCol);
            _crosshairTop = FpsUiBuilderUtil.CreatePanel(chRoot.transform, "Top", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 14f), new Vector2(2.5f, 12f), chCol).rectTransform;
            _crosshairBottom = FpsUiBuilderUtil.CreatePanel(chRoot.transform, "Bottom", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -14f), new Vector2(2.5f, 12f), chCol).rectTransform;
            _crosshairLeft = FpsUiBuilderUtil.CreatePanel(chRoot.transform, "Left", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-14f, 0f), new Vector2(12f, 2.5f), chCol).rectTransform;
            _crosshairRight = FpsUiBuilderUtil.CreatePanel(chRoot.transform, "Right", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(14f, 0f), new Vector2(12f, 2.5f), chCol).rectTransform;

            // 3. Hitmarker X
            var hmGo = new GameObject("HitmarkerX");
            hmGo.transform.SetParent(transform, false);
            _hitmarkerRoot = hmGo.AddComponent<RectTransform>();
            _hitmarkerRoot.anchorMin = new Vector2(0.5f, 0.5f);
            _hitmarkerRoot.anchorMax = new Vector2(0.5f, 0.5f);
            _hitmarkerRoot.sizeDelta = new Vector2(30f, 30f);

            _hitmarkerBarA = FpsUiBuilderUtil.CreatePanel(hmGo.transform, "BarA", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(26f, 3f), new Color(1f, 1f, 1f, 0f));
            _hitmarkerBarA.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);
            _hitmarkerBarB = FpsUiBuilderUtil.CreatePanel(hmGo.transform, "BarB", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(26f, 3f), new Color(1f, 1f, 1f, 0f));
            _hitmarkerBarB.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -45f);

            // 4. Top-Center Round Timer & Score Banner
            var topBar = FpsUiBuilderUtil.CreatePanel(transform, "TopScoreBar", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -14f), new Vector2(560f, 68f), new Color(0.06f, 0.08f, 0.12f, 0.78f), panelSprite);
            _scoreHeaderText = FpsUiBuilderUtil.CreateLabel(topBar.transform, "ScoreHeader", font, 24, TextAnchor.UpperCenter, new Vector2(0f, 0.42f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -6f), Vector2.zero, Color.white, "YOU 0   |   01:30   |   0 BOTS", FontStyle.Bold);
            _bannerText = FpsUiBuilderUtil.CreateLabel(topBar.transform, "PhaseBanner", font, 15, TextAnchor.LowerCenter, new Vector2(0f, 0f), new Vector2(1f, 0.45f), new Vector2(0.5f, 0f), new Vector2(0f, 6f), Vector2.zero, new Color(1f, 0.82f, 0.25f), "ROUND 1 — WARMUP", FontStyle.Bold);

            // 5. Bottom-Left HP, Armor & Credits Panel
            var vitalsPanel = FpsUiBuilderUtil.CreatePanel(transform, "VitalsPanel", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(24f, 24f), new Vector2(330f, 112f), new Color(0.06f, 0.08f, 0.12f, 0.78f), panelSprite);
            _hpText = FpsUiBuilderUtil.CreateLabel(vitalsPanel.transform, "HpLabel", font, 20, TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(14f, -10f), new Vector2(-28f, 26f), new Color(0.35f, 0.98f, 0.52f), "HP 100", FontStyle.Bold);
            var hpTrack = FpsUiBuilderUtil.CreatePanel(vitalsPanel.transform, "HpTrack", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(14f, -38f), new Vector2(-28f, 12f), new Color(0.18f, 0.22f, 0.28f, 0.9f));
            _hpFillBar = FpsUiBuilderUtil.CreatePanel(hpTrack.transform, "HpFill", Vector2.zero, Vector2.one, new Vector2(0f, 0.5f), Vector2.zero, Vector2.zero, new Color(0.22f, 0.92f, 0.48f, 1f));

            _armorText = FpsUiBuilderUtil.CreateLabel(vitalsPanel.transform, "ArmorLabel", font, 16, TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(0.55f, 1f), new Vector2(0f, 1f), new Vector2(14f, -56f), new Vector2(0f, 22f), new Color(0.35f, 0.85f, 1f), "ARMOR 50", FontStyle.Bold);
            _creditsText = FpsUiBuilderUtil.CreateLabel(vitalsPanel.transform, "CreditsLabel", font, 16, TextAnchor.MiddleRight, new Vector2(0.5f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-14f, -56f), new Vector2(0f, 22f), new Color(1f, 0.84f, 0.28f), "$1600 Cr", FontStyle.Bold);
            var armorTrack = FpsUiBuilderUtil.CreatePanel(vitalsPanel.transform, "ArmorTrack", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(14f, -82f), new Vector2(-28f, 10f), new Color(0.18f, 0.22f, 0.28f, 0.9f));
            _armorFillBar = FpsUiBuilderUtil.CreatePanel(armorTrack.transform, "ArmorFill", Vector2.zero, Vector2.one, new Vector2(0f, 0.5f), Vector2.zero, Vector2.zero, new Color(0.22f, 0.78f, 1f, 1f));

            // 6. Bottom-Right Weapon, Ammo & Reload Progress Panel
            var ammoPanel = FpsUiBuilderUtil.CreatePanel(transform, "AmmoPanel", new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-24f, 24f), new Vector2(330f, 112f), new Color(0.06f, 0.08f, 0.12f, 0.78f), panelSprite);
            _weaponNameText = FpsUiBuilderUtil.CreateLabel(ammoPanel.transform, "WeaponName", font, 18, TextAnchor.UpperRight, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-14f, -10f), new Vector2(-28f, 26f), new Color(0.35f, 0.92f, 1f), "M4X Tactical Rifle", FontStyle.Bold);
            _ammoText = FpsUiBuilderUtil.CreateLabel(ammoPanel.transform, "AmmoCount", font, 34, TextAnchor.MiddleRight, new Vector2(0f, 0.25f), new Vector2(1f, 0.82f), new Vector2(1f, 0.5f), new Vector2(-14f, 0f), new Vector2(-28f, 0f), Color.white, "30 / 90", FontStyle.Bold);

            var reloadTrack = FpsUiBuilderUtil.CreatePanel(ammoPanel.transform, "ReloadTrack", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 12f), new Vector2(-28f, 10f), new Color(0.2f, 0.22f, 0.28f, 0.92f));
            _reloadBarRoot = reloadTrack.gameObject;
            _reloadFillBar = FpsUiBuilderUtil.CreatePanel(reloadTrack.transform, "ReloadFill", Vector2.zero, Vector2.one, new Vector2(0f, 0.5f), Vector2.zero, Vector2.zero, new Color(1f, 0.82f, 0.2f, 1f));
            _reloadBarRoot.SetActive(false);

            // 7. Bottom-Center 4-Slot Weapon Bar + Controls Strip
            var slotBar = FpsUiBuilderUtil.CreatePanel(transform, "WeaponSlotBar", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 44f), new Vector2(512f, 44f), new Color(0.05f, 0.07f, 0.11f, 0.65f), panelSprite);
            string[] slotNames = { "[1] RIFLE", "[2] SMG", "[3] SNIPER", "[4] SHOTGUN" };
            _weaponSlotBgs = new Image[4];
            _weaponSlotLabels = new Text[4];
            for (int i = 0; i < 4; i++)
            {
                float x = -186f + i * 124f;
                var bg = FpsUiBuilderUtil.CreatePanel(slotBar.transform, $"Slot_{i + 1}", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(x, 0f), new Vector2(116f, 34f), new Color(0.16f, 0.2f, 0.27f, 0.85f), panelSprite);
                var lbl = FpsUiBuilderUtil.CreateLabel(bg.transform, "Label", font, 13, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, Color.white, slotNames[i], FontStyle.Bold);
                _weaponSlotBgs[i] = bg;
                _weaponSlotLabels[i] = lbl;
            }

            FpsUiBuilderUtil.CreateLabel(transform, "ControlsHint", font, 13, TextAnchor.LowerCenter, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 14f), new Vector2(960f, 24f), new Color(0.82f, 0.86f, 0.92f, 0.85f), "WASD Move | Shift Sprint | C Crouch | Space Jump | LMB Shoot | RMB ADS | 1-4 Weapons | R Reload | B Buy | Tab Score | P/Esc Pause");

            // 8. Top-Right Tactical Minimap Radar
            var radarBg = FpsUiBuilderUtil.CreatePanel(transform, "TacticalRadar", new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-24f, -18f), new Vector2(176f, 176f), new Color(0.05f, 0.09f, 0.13f, 0.84f), panelSprite);
            FpsUiBuilderUtil.CreatePanel(radarBg.transform, "GridH", new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(-12f, 1.5f), new Color(0.25f, 0.55f, 0.65f, 0.35f));
            FpsUiBuilderUtil.CreatePanel(radarBg.transform, "GridV", new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1.5f, -12f), new Color(0.25f, 0.55f, 0.65f, 0.35f));
            FpsUiBuilderUtil.CreateLabel(radarBg.transform, "RadarTitle", font, 11, TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(8f, -4f), new Vector2(-16f, 18f), new Color(0.45f, 0.9f, 1f, 0.85f), "RADAR // SECTOR-09", FontStyle.Bold);

            _radarPlayerArrow = FpsUiBuilderUtil.CreatePanel(radarBg.transform, "PlayerArrow", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(10f, 14f), new Color(0.2f, 1f, 0.52f, 1f)).rectTransform;
            _radarBotDots = new RectTransform[FpsMatchState.MaxRadarBots];
            for (int i = 0; i < FpsMatchState.MaxRadarBots; i++)
            {
                var dot = FpsUiBuilderUtil.CreatePanel(radarBg.transform, $"BotDot_{i}", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(9f, 9f), new Color(1f, 0.25f, 0.25f, 1f));
                dot.gameObject.SetActive(false);
                _radarBotDots[i] = dot.rectTransform;
            }

            // 9. Killfeed Panel (Top-Left)
            var kfPanel = FpsUiBuilderUtil.CreatePanel(transform, "KillFeedPanel", new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(24f, -18f), new Vector2(420f, 170f), new Color(0.05f, 0.07f, 0.11f, 0.45f), panelSprite);
            _killFeedText = FpsUiBuilderUtil.CreateLabel(kfPanel.transform, "KillFeedText", font, 15, TextAnchor.UpperLeft, Vector2.zero, Vector2.one, new Vector2(0f, 1f), new Vector2(10f, -8f), new Vector2(-20f, -16f), new Color(0.95f, 0.95f, 0.98f), string.Empty);
        }

        public void RenderBanner(string banner)
        {
            if (_bannerText != null) _bannerText.text = banner;
        }

        public void RenderScoreAndTimer(int playerScore, int botScore, float timerSeconds)
        {
            if (_scoreHeaderText == null) return;
            int total = Mathf.Max(0, Mathf.CeilToInt(timerSeconds));
            int mins = total / 60;
            int secs = total % 60;
            _scoreHeaderText.text = $"YOU  {playerScore}   |   {mins:00}:{secs:00}   |   {botScore}  BOTS";
        }

        public void RenderVitals(int hp, int armor, int credits)
        {
            if (_hpText != null) _hpText.text = $"HP  {hp}";
            if (_armorText != null) _armorText.text = $"ARMOR  {armor}";
            if (_creditsText != null) _creditsText.text = $"{credits} Cr";

            if (_hpFillBar != null)
            {
                float r = Mathf.Clamp01(hp / 100f);
                _hpFillBar.rectTransform.anchorMax = new Vector2(r, 1f);
                _hpFillBar.color = hp <= 30 ? new Color(1f, 0.25f, 0.22f) : new Color(0.22f, 0.92f, 0.48f);
            }

            if (_armorFillBar != null)
            {
                float r = Mathf.Clamp01(armor / 100f);
                _armorFillBar.rectTransform.anchorMax = new Vector2(r, 1f);
            }
        }

        public void RenderWeapon(string weaponName, string weaponId, int ammo, int reserve, bool isReloading, float reloadProgress)
        {
            if (_weaponNameText != null) _weaponNameText.text = isReloading ? $"{weaponName} (RELOADING)" : weaponName;
            if (_ammoText != null) _ammoText.text = $"{ammo} / {reserve}";

            if (_reloadBarRoot != null) _reloadBarRoot.SetActive(isReloading);
            if (_reloadFillBar != null && isReloading)
                _reloadFillBar.rectTransform.anchorMax = new Vector2(Mathf.Clamp01(reloadProgress), 1f);

            if (_weaponSlotBgs != null && _weaponSlotBgs.Length == 4)
            {
                for (int i = 0; i < 4; i++)
                {
                    bool active = i < WeaponConfigRepository.OrderedIds.Length && WeaponConfigRepository.OrderedIds[i] == weaponId;
                    if (_weaponSlotBgs[i] != null)
                        _weaponSlotBgs[i].color = active ? new Color(0.16f, 0.56f, 0.78f, 0.95f) : new Color(0.13f, 0.16f, 0.22f, 0.78f);
                    if (_weaponSlotLabels != null && i < _weaponSlotLabels.Length && _weaponSlotLabels[i] != null)
                        _weaponSlotLabels[i].color = active ? new Color(1f, 0.95f, 0.65f) : new Color(0.75f, 0.8f, 0.88f);
                }
            }
        }

        public void RenderCrosshair(float spreadDegrees)
        {
            float gap = 8f + Mathf.Clamp(spreadDegrees, 0f, 10f) * 5.2f;
            if (_crosshairTop != null) _crosshairTop.anchoredPosition = new Vector2(0f, gap + 6f);
            if (_crosshairBottom != null) _crosshairBottom.anchoredPosition = new Vector2(0f, -(gap + 6f));
            if (_crosshairLeft != null) _crosshairLeft.anchoredPosition = new Vector2(-(gap + 6f), 0f);
            if (_crosshairRight != null) _crosshairRight.anchoredPosition = new Vector2(gap + 6f, 0f);
        }

        public void RenderHitmarker(float alpha, bool isHeadshot, float scale)
        {
            if (_hitmarkerRoot == null) return;
            _hitmarkerRoot.localScale = Vector3.one * scale;
            Color c = isHeadshot ? new Color(1f, 0.18f, 0.24f, alpha) : new Color(1f, 1f, 1f, alpha);
            if (_hitmarkerBarA != null) _hitmarkerBarA.color = c;
            if (_hitmarkerBarB != null) _hitmarkerBarB.color = c;
        }

        public void RenderDamageVignette(float alpha)
        {
            if (_damageVignette != null)
                _damageVignette.color = new Color(0.88f, 0.08f, 0.08f, Mathf.Clamp01(alpha) * 0.42f);
        }

        public void RenderRadar(Vector3 playerPos, float playerYawDeg, int botCount, Vector3[] botPositions, bool[] botAliveFlags)
        {
            if (_radarBotDots == null) return;
            if (_radarPlayerArrow != null)
                _radarPlayerArrow.localRotation = Quaternion.identity;

            float rad = playerYawDeg * Mathf.Deg2Rad;
            float cos = Mathf.Cos(rad);
            float sin = Mathf.Sin(rad);
            const float radarScale = 2.9f;
            const float maxRadius = 72f;

            for (int i = 0; i < _radarBotDots.Length; i++)
            {
                var dot = _radarBotDots[i];
                if (dot == null) continue;

                bool show = i < botCount && botAliveFlags[i];
                if (dot.gameObject.activeSelf != show)
                    dot.gameObject.SetActive(show);

                if (!show) continue;

                float dx = botPositions[i].x - playerPos.x;
                float dz = botPositions[i].z - playerPos.z;
                // Rotate into player-forward-up radar frame
                float rx = (dx * cos - dz * sin) * radarScale;
                float ry = (dx * sin + dz * cos) * radarScale;
                Vector2 pos = new Vector2(rx, ry);
                if (pos.magnitude > maxRadius)
                    pos = pos.normalized * maxRadius;
                dot.anchoredPosition = pos;
            }
        }

        public void RenderKillFeed(ReactiveList<string> entries)
        {
            if (_killFeedText == null) return;
            _sb.Clear();
            for (int i = 0; i < entries.Count; i++)
                _sb.AppendLine(entries[i]);
            _killFeedText.text = _sb.ToString();
        }
    }
}
