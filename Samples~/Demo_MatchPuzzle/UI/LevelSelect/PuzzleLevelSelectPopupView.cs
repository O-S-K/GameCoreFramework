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
    public sealed class PuzzleLevelSelectPopupView : UIViewBase, IBackHandler
    {
        [SerializeField] private PuzzleLevelVirtualGrid _grid;
        [SerializeField] private Text _totalStarsText;
        [SerializeField] private Button _jumpCurrentBtn;
        [SerializeField] private Button _closeBtn;

        public PuzzleLevelVirtualGrid Grid => _grid;
        public event Action OnCloseClicked;
        public event Action OnJumpToCurrentClicked;

        private void Awake()
        {
            if (_closeBtn != null)
                _closeBtn.onClick.AddListener(() => OnCloseClicked?.Invoke());
            if (_jumpCurrentBtn != null)
                _jumpCurrentBtn.onClick.AddListener(() => OnJumpToCurrentClicked?.Invoke());
        }

        public bool HandleBack()
        {
            OnCloseClicked?.Invoke();
            return true;
        }

        public void RenderSummary(int totalStars, int highestUnlocked)
        {
            if (_totalStarsText != null)
                _totalStarsText.text = $"SAGA MAP (100 LEVELS)   |   ★ {totalStars} / 300   |   UNLOCKED: LV {highestUnlocked}";
        }

        public void BuildProceduralLayout(LevelGridItemView itemTemplate, Sprite panelSprite = null)
        {
            var rect = PuzzleUiHelper.EnsureRectTransform(gameObject);
            PuzzleUiHelper.StretchFull(rect);

            gameObject.AddComponent<Image>().color = new Color(0.02f, 0.04f, 0.08f, 0.84f);

            var panel = new GameObject("Panel");
            panel.transform.SetParent(transform, false);
            PuzzleUiHelper.ApplyPanelStyle(panel.AddComponent<Image>(), panelSprite, new Color(0.10f, 0.13f, 0.21f, 0.98f));
            var pr = PuzzleUiHelper.EnsureRectTransform(panel);
            pr.sizeDelta = new Vector2(880f, 1280f);

            var font = PuzzleUiHelper.LoadFont();

            var title = PuzzleUiHelper.CreateText(panel.transform, "Title", font, 32, "100-LEVEL SAGA MAP", new Color(1f, 0.88f, 0.30f), TextAnchor.MiddleCenter, FontStyle.Bold);
            title.rectTransform.anchorMin = new Vector2(0.5f, 1f);
            title.rectTransform.anchorMax = new Vector2(0.5f, 1f);
            title.rectTransform.anchoredPosition = new Vector2(0f, -44f);
            title.rectTransform.sizeDelta = new Vector2(820f, 48f);

            _totalStarsText = PuzzleUiHelper.CreateText(panel.transform, "Summary", font, 20, "SAGA MAP (100 LEVELS)   |   ★ 0 / 300", new Color(0.78f, 0.88f, 1f), TextAnchor.MiddleCenter);
            _totalStarsText.rectTransform.anchorMin = new Vector2(0.5f, 1f);
            _totalStarsText.rectTransform.anchorMax = new Vector2(0.5f, 1f);
            _totalStarsText.rectTransform.anchoredPosition = new Vector2(0f, -90f);
            _totalStarsText.rectTransform.sizeDelta = new Vector2(820f, 36f);

            // VirtualScrollView (4-column Grid, ZERO LayoutGroup!)
            var scrollGo = new GameObject("ScrollView");
            scrollGo.transform.SetParent(panel.transform, false);
            var scrollRect = scrollGo.AddComponent<ScrollRect>();
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Elastic;
            scrollRect.scrollSensitivity = 35f;

            PuzzleUiHelper.ApplyPanelStyle(scrollGo.AddComponent<Image>(), panelSprite, new Color(0.06f, 0.08f, 0.14f, 1f));
            scrollGo.AddComponent<RectMask2D>();
            var sr = PuzzleUiHelper.EnsureRectTransform(scrollGo);
            sr.anchoredPosition = new Vector2(0f, -10f);
            sr.sizeDelta = new Vector2(812f, 980f);

            var contentGo = new GameObject("Content");
            contentGo.transform.SetParent(scrollGo.transform, false);
            var contentRect = PuzzleUiHelper.EnsureRectTransform(contentGo);
            contentRect.anchorMin = new Vector2(0f, 1f);
            contentRect.anchorMax = new Vector2(1f, 1f);
            contentRect.pivot = new Vector2(0.5f, 1f);
            scrollRect.viewport = sr;
            scrollRect.content = contentRect;

            _grid = scrollGo.AddComponent<PuzzleLevelVirtualGrid>();
            _grid.ConfigureRuntime(
                itemTemplate,
                ScrollAxis.Vertical,
                crossAxisCount: 4,
                itemSize: new Vector2(180f, 136f),
                spacing: new Vector2(16f, 16f),
                paddingStart: new Vector2(22f, 20f),
                paddingEnd: new Vector2(22f, 24f),
                bufferLines: 2);

            // Footer buttons
            _jumpCurrentBtn = PuzzleUiHelper.CreateStyledButton(
                panel.transform, "JumpCurrentBtn", font, "JUMP TO CURRENT", 20,
                new Vector2(-170f, -582f), new Vector2(290f, 64f),
                new Color(0.20f, 0.56f, 0.88f, 1f), panelSprite, out _);

            _closeBtn = PuzzleUiHelper.CreateStyledButton(
                panel.transform, "CloseBtn", font, "CLOSE", 22,
                new Vector2(170f, -582f), new Vector2(240f, 64f),
                new Color(0.78f, 0.26f, 0.30f, 1f), panelSprite, out _);
        }
    }
}
