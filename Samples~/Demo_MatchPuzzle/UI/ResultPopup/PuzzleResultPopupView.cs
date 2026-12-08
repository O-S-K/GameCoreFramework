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
    public sealed class PuzzleResultPopupView : UIViewBase
    {
        [SerializeField] private Text _titleText;
        [SerializeField] private Text _starsText;
        [SerializeField] private Text _detailsText;
        [SerializeField] private Button _actionBtn;
        [SerializeField] private Text _btnText;
        [SerializeField] private Button _rescueBtn;

        public event Action OnActionClicked;
        public event Action OnRescueClicked;

        private void Awake()
        {
            if (_actionBtn != null)
                _actionBtn.onClick.AddListener(() => OnActionClicked?.Invoke());
            if (_rescueBtn != null)
                _rescueBtn.onClick.AddListener(() => OnRescueClicked?.Invoke());
        }

        public void BuildProceduralLayout(Sprite panelSprite = null)
        {
            var rect = PuzzleUiHelper.EnsureRectTransform(gameObject);
            PuzzleUiHelper.StretchFull(rect);
            gameObject.AddComponent<Image>().color = new Color(0.02f, 0.04f, 0.08f, 0.80f);

            var panel = new GameObject("Panel");
            panel.transform.SetParent(transform, false);
            PuzzleUiHelper.ApplyPanelStyle(panel.AddComponent<Image>(), panelSprite, new Color(0.13f, 0.17f, 0.28f, 0.98f));
            var pr = PuzzleUiHelper.EnsureRectTransform(panel);
            pr.sizeDelta = new Vector2(680f, 520f);

            var font = PuzzleUiHelper.LoadFont();

            _titleText = PuzzleUiHelper.CreateText(panel.transform, "Title", font, 38, "LEVEL CLEARED!", new Color(1f, 0.88f, 0.25f), TextAnchor.MiddleCenter, FontStyle.Bold);
            _titleText.rectTransform.anchoredPosition = new Vector2(0f, 180f);
            _titleText.rectTransform.sizeDelta = new Vector2(620f, 60f);

            _starsText = PuzzleUiHelper.CreateText(panel.transform, "Stars", font, 52, "★ ★ ★", new Color(1f, 0.85f, 0.18f), TextAnchor.MiddleCenter, FontStyle.Bold);
            _starsText.rectTransform.anchoredPosition = new Vector2(0f, 100f);
            _starsText.rectTransform.sizeDelta = new Vector2(540f, 70f);

            _detailsText = PuzzleUiHelper.CreateText(panel.transform, "Details", font, 24, "Score: 1,200", Color.white, TextAnchor.MiddleCenter);
            _detailsText.rectTransform.anchoredPosition = new Vector2(0f, 5f);
            _detailsText.rectTransform.sizeDelta = new Vector2(600f, 110f);

            _rescueBtn = PuzzleUiHelper.CreateStyledButton(
                panel.transform, "RescueBtn", font, "USE +5 MOVES", 22,
                new Vector2(0f, -104f), new Vector2(320f, 64f),
                new Color(0.22f, 0.62f, 0.88f, 1f), panelSprite, out _);

            _actionBtn = PuzzleUiHelper.CreateStyledButton(
                panel.transform, "ActionBtn", font, "NEXT LEVEL", 24,
                new Vector2(0f, -186f), new Vector2(320f, 68f),
                new Color(0.24f, 0.76f, 0.42f, 1f), panelSprite, out _btnText);
        }

        public void Render(PuzzleResultPopupModel m)
        {
            if (_titleText != null)
            {
                _titleText.text = m.Won ? $"LEVEL {m.LevelId} CLEARED!" : $"OUT OF MOVES!";
                _titleText.color = m.Won ? new Color(1f, 0.88f, 0.25f) : new Color(1f, 0.42f, 0.36f);
            }

            if (_starsText != null)
            {
                _starsText.text = m.Won
                    ? (m.Stars >= 3 ? "★ ★ ★" : (m.Stars == 2 ? "★ ★ ☆" : "★ ☆ ☆"))
                    : "☆ ☆ ☆";
            }

            if (_detailsText != null)
            {
                _detailsText.text = m.Won
                    ? $"Final Score: {m.Score:N0}\nMoves Bonus: +{m.MovesBonus:N0}   |   Coins: +{m.CoinsEarned}"
                    : $"Level {m.LevelId}  |  Score: {m.Score:N0}\nUse +5 Moves or retry to beat the stage!";
            }

            if (_btnText != null)
                _btnText.text = m.Won ? "NEXT LEVEL" : "RETRY";

            if (_rescueBtn != null)
                _rescueBtn.gameObject.SetActive(!m.Won && m.CanRescueWithExtraMoves);
        }
    }
}
