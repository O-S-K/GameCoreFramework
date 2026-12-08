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
    // 3. BUY / LOADOUT MENU VIEW + PRESENTER (IBackHandler)
    // =========================================================================
    public sealed class FpsBuyMenuView : UIViewBase, IBackHandler
    {
        [SerializeField] private Text _creditsText;
        [SerializeField] private Text _statusText;
        [SerializeField] private Button[] _weaponButtons;
        [SerializeField] private Text[] _weaponButtonLabels;
        [SerializeField] private Button _armorButton;
        [SerializeField] private Text _armorButtonLabel;
        [SerializeField] private Button _closeButton;

        public event Action<string> WeaponBuyClicked;
        public event Action ArmorBuyClicked;
        public event Action CloseClicked;

        public void BuildProceduralLayout(Sprite panelSprite = null)
        {
            FpsUiBuilderUtil.EnsureStretchRoot(gameObject);
            var font = FpsUiBuilderUtil.GetBuiltinFont();

            var dim = FpsUiBuilderUtil.CreatePanel(transform, "Backdrop", Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, new Color(0.02f, 0.04f, 0.07f, 0.65f), null, raycastTarget: true);
            var card = FpsUiBuilderUtil.CreatePanel(dim.transform, "BuyCard", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(680f, 440f), new Color(0.08f, 0.11f, 0.16f, 0.96f), panelSprite, raycastTarget: true);

            FpsUiBuilderUtil.CreateLabel(card.transform, "Title", font, 26, TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(0.65f, 1f), new Vector2(0f, 1f), new Vector2(24f, -18f), new Vector2(0f, 38f), new Color(0.35f, 0.92f, 1f), "ARMORY & LOADOUT (B)", FontStyle.Bold);
            _creditsText = FpsUiBuilderUtil.CreateLabel(card.transform, "Credits", font, 24, TextAnchor.UpperRight, new Vector2(0.5f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-24f, -18f), new Vector2(0f, 38f), new Color(1f, 0.85f, 0.25f), "1600 Cr", FontStyle.Bold);
            _statusText = FpsUiBuilderUtil.CreateLabel(card.transform, "Status", font, 14, TextAnchor.MiddleCenter, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -62f), new Vector2(-40f, 24f), new Color(0.8f, 0.9f, 0.95f), "Select a weapon to purchase/refill ammo or upgrade armor.");

            _weaponButtons = new Button[4];
            _weaponButtonLabels = new Text[4];
            Vector2[] positions = { new(-160f, 64f), new(160f, 64f), new(-160f, -34f), new(160f, -34f) };
            for (int i = 0; i < 4; i++)
            {
                _weaponButtons[i] = FpsUiBuilderUtil.CreateButton(
                    card.transform,
                    $"WeaponBtn_{i}",
                    font,
                    $"WEAPON {i + 1}",
                    positions[i],
                    new Vector2(296f, 82f),
                    new Color(0.14f, 0.2f, 0.28f, 1f),
                    Color.white,
                    out _weaponButtonLabels[i],
                    panelSprite,
                    15);
            }

            _armorButton = FpsUiBuilderUtil.CreateButton(card.transform, "BtnArmor", font, "BUY TACTICAL ARMOR (+50 AP) — 200 Cr", new Vector2(0f, -124f), new Vector2(616f, 48f), new Color(0.14f, 0.44f, 0.62f, 1f), Color.white, out _armorButtonLabel, panelSprite, 17);
            _closeButton = FpsUiBuilderUtil.CreateButton(card.transform, "BtnClose", font, "CLOSE ARMORY (ESC / B)", new Vector2(0f, -182f), new Vector2(260f, 38f), new Color(0.28f, 0.32f, 0.4f, 1f), Color.white, out _, panelSprite, 15);
        }

        public void RenderShop(IConfigRepository<string, WeaponConfig> repo, int credits, int armor, string activeWeaponId, string feedback)
        {
            if (_creditsText != null) _creditsText.text = $"{credits} Cr";
            if (_statusText != null && !string.IsNullOrEmpty(feedback)) _statusText.text = feedback;

            if (_weaponButtons != null)
            {
                for (int i = 0; i < _weaponButtons.Length && i < WeaponConfigRepository.OrderedIds.Length; i++)
                {
                    string id = WeaponConfigRepository.OrderedIds[i];
                    if (!repo.TryGet(id, out var cfg)) continue;

                    var btn = _weaponButtons[i];
                    var lbl = _weaponButtonLabels[i];
                    if (lbl != null)
                    {
                        string equippedTag = id == activeWeaponId ? " [EQUIPPED]" : string.Empty;
                        string pelletInfo = cfg.PelletCount > 1 ? $"x{cfg.PelletCount}" : string.Empty;
                        lbl.text = $"[{i + 1}] {cfg.DisplayName}{equippedTag}\nDMG {cfg.Damage}{pelletInfo} | MAG {cfg.MagazineSize} | {cfg.CreditCost} Cr";
                    }

                    if (btn != null)
                    {
                        btn.onClick.RemoveAllListeners();
                        string capturedId = id;
                        btn.onClick.AddListener(() => WeaponBuyClicked?.Invoke(capturedId));
                    }
                }
            }

            if (_armorButtonLabel != null)
                _armorButtonLabel.text = armor >= 100 ? "TACTICAL ARMOR FULL (100 / 100 AP)" : $"BUY TACTICAL ARMOR (+50 AP) — 200 Cr  [Current: {armor} AP]";

            if (_armorButton != null)
            {
                _armorButton.onClick.RemoveAllListeners();
                _armorButton.onClick.AddListener(() => ArmorBuyClicked?.Invoke());
            }

            if (_closeButton != null)
            {
                _closeButton.onClick.RemoveAllListeners();
                _closeButton.onClick.AddListener(() => CloseClicked?.Invoke());
            }
        }

        public bool HandleBack()
        {
            CloseClicked?.Invoke();
            return true;
        }
    }
}
