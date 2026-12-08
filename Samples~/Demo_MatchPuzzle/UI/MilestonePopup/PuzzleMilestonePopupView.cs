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
    public sealed class PuzzleMilestonePopupView : UIViewBase, IBackHandler
    {
        [SerializeField] private Text _titleText;
        [SerializeField] private Text _rewardText;
        [SerializeField] private Button _claimBtn;

        public event Action OnClaimClicked;

        private void Awake()
        {
            if (_claimBtn != null)
                _claimBtn.onClick.AddListener(() => OnClaimClicked?.Invoke());
        }

        public bool HandleBack()
        {
            OnClaimClicked?.Invoke();
            return true;
        }

        public void Render(PuzzleMilestonePopupModel m)
        {
            if (_titleText != null)
                _titleText.text = $"MILESTONE CHEST — LEVEL {m.MilestoneLevel}!";
            if (_rewardText != null)
                _rewardText.text = $"REWARDS UNLOCKED:\n\n+{m.Coins} COINS\n+{m.Hammers} HAMMER   |   +{m.Shuffles} SHUFFLE   |   +{m.ExtraMoves} (+5 MOVES)";
        }

        public void BuildProceduralLayout(Sprite panelSprite = null)
        {
            var rect = PuzzleUiHelper.EnsureRectTransform(gameObject);
            PuzzleUiHelper.StretchFull(rect);
            gameObject.AddComponent<Image>().color = new Color(0.02f, 0.03f, 0.08f, 0.84f);

            var panel = new GameObject("Panel");
            panel.transform.SetParent(transform, false);
            PuzzleUiHelper.ApplyPanelStyle(panel.AddComponent<Image>(), panelSprite, new Color(0.22f, 0.15f, 0.08f, 0.98f));
            var pr = PuzzleUiHelper.EnsureRectTransform(panel);
            pr.sizeDelta = new Vector2(680f, 480f);

            var font = PuzzleUiHelper.LoadFont();

            _titleText = PuzzleUiHelper.CreateText(panel.transform, "Title", font, 34, "MILESTONE CHEST!", new Color(1f, 0.86f, 0.22f), TextAnchor.MiddleCenter, FontStyle.Bold);
            _titleText.rectTransform.anchoredPosition = new Vector2(0f, 165f);
            _titleText.rectTransform.sizeDelta = new Vector2(620f, 56f);

            _rewardText = PuzzleUiHelper.CreateText(panel.transform, "Rewards", font, 24, "+150 COINS\n+1 HAMMER | +1 SHUFFLE | +1 (+5 MOVES)", Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            _rewardText.rectTransform.anchoredPosition = new Vector2(0f, 20f);
            _rewardText.rectTransform.sizeDelta = new Vector2(620f, 180f);

            _claimBtn = PuzzleUiHelper.CreateStyledButton(
                panel.transform, "ClaimBtn", font, "CLAIM REWARDS!", 24,
                new Vector2(0f, -155f), new Vector2(320f, 70f),
                new Color(0.92f, 0.66f, 0.14f, 1f), panelSprite, out _);
        }
    }
}
