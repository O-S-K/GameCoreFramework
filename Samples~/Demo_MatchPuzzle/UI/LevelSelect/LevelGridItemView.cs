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
    // 1. VIRTUAL SCROLLVIEW 100-LEVEL SAGA MAP
    // ===========================
    public sealed class LevelGridItemView : MonoBehaviour, IVirtualScrollItem<LevelEntryModel>
    {
        private static readonly Color[] ChapterColors =
        {
            new(0.18f, 0.54f, 0.76f, 1f),
            new(0.20f, 0.62f, 0.68f, 1f),
            new(0.46f, 0.34f, 0.76f, 1f),
            new(0.74f, 0.38f, 0.28f, 1f),
            new(0.76f, 0.56f, 0.16f, 1f)
        };

        private static readonly string[] CachedLevelLabels = BuildLevelLabels();

        [SerializeField] private Button _button;
        [SerializeField] private Image _bg;
        [SerializeField] private Image _border;
        [SerializeField] private Text _levelLabel;
        [SerializeField] private Text _starsLabel;
        [SerializeField] private Text _badgeLabel;

        private LevelEntryModel _model;

        private static string[] BuildLevelLabels()
        {
            var arr = new string[101];
            for (int i = 0; i <= 100; i++) arr[i] = $"LV {i}";
            return arr;
        }

        private void Awake()
        {
            if (_button != null)
                _button.onClick.AddListener(HandleClick);
        }

        private void HandleClick()
        {
            if (_model != null && _model.Unlocked)
                _model.OnSelect?.Invoke(_model.LevelId);
        }

        public void BuildProceduralItem(Sprite panelSprite = null)
        {
            var rt = PuzzleUiHelper.EnsureRectTransform(gameObject);
            rt.sizeDelta = new Vector2(180f, 136f);

            _border = gameObject.AddComponent<Image>();
            PuzzleUiHelper.ApplyPanelStyle(_border, panelSprite, new Color(0.25f, 0.32f, 0.45f, 1f));

            var innerGo = new GameObject("InnerBg");
            innerGo.transform.SetParent(transform, false);
            _bg = innerGo.AddComponent<Image>();
            PuzzleUiHelper.ApplyPanelStyle(_bg, panelSprite, ChapterColors[0]);
            PuzzleUiHelper.StretchFull(PuzzleUiHelper.EnsureRectTransform(innerGo), 4f, 4f);

            _button = gameObject.AddComponent<Button>();
            _button.targetGraphic = _bg;

            var font = PuzzleUiHelper.LoadFont();
            _levelLabel = PuzzleUiHelper.CreateText(transform, "LevelLabel", font, 24, "LV 1", Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            var lr = _levelLabel.rectTransform;
            lr.anchorMin = new Vector2(0f, 0.42f);
            lr.anchorMax = new Vector2(1f, 0.92f);
            lr.offsetMin = Vector2.zero;
            lr.offsetMax = Vector2.zero;

            _starsLabel = PuzzleUiHelper.CreateText(transform, "StarsLabel", font, 20, "OPEN", new Color(1f, 0.88f, 0.25f), TextAnchor.MiddleCenter, FontStyle.Bold);
            var sr = _starsLabel.rectTransform;
            sr.anchorMin = new Vector2(0f, 0.06f);
            sr.anchorMax = new Vector2(1f, 0.45f);
            sr.offsetMin = Vector2.zero;
            sr.offsetMax = Vector2.zero;

            _badgeLabel = PuzzleUiHelper.CreateText(transform, "BadgeLabel", font, 13, "", new Color(1f, 0.92f, 0.35f), TextAnchor.UpperRight, FontStyle.Bold);
            var br = _badgeLabel.rectTransform;
            PuzzleUiHelper.StretchFull(br, 8f, 6f);
        }

        public void Bind(int index, LevelEntryModel model)
        {
            _model = model;
            if (model == null) return;

            int chap = Mathf.Clamp(model.ChapterIndex, 0, ChapterColors.Length - 1);
            if (_bg != null)
            {
                _bg.color = model.Unlocked
                    ? (model.IsCurrent ? Color.Lerp(ChapterColors[chap], new Color(0.95f, 0.72f, 0.15f), 0.35f) : ChapterColors[chap])
                    : new Color(0.20f, 0.22f, 0.27f, 1f);
            }

            if (_border != null)
            {
                _border.color = model.IsCurrent
                    ? new Color(1f, 0.86f, 0.25f, 1f)
                    : (model.Unlocked ? new Color(0.55f, 0.78f, 0.95f, 0.65f) : new Color(0.14f, 0.15f, 0.19f, 1f));
            }

            if (_levelLabel != null)
            {
                _levelLabel.text = model.LevelId >= 0 && model.LevelId < CachedLevelLabels.Length
                    ? CachedLevelLabels[model.LevelId]
                    : $"LV {model.LevelId}";
                _levelLabel.color = model.Unlocked ? Color.white : new Color(0.6f, 0.62f, 0.68f);
            }

            if (_starsLabel != null)
            {
                if (!model.Unlocked)
                {
                    _starsLabel.text = "LOCKED";
                    _starsLabel.color = new Color(0.5f, 0.52f, 0.58f);
                }
                else if (model.Stars > 0)
                {
                    _starsLabel.text = model.Stars == 3 ? "★ ★ ★" : (model.Stars == 2 ? "★ ★ ☆" : "★ ☆ ☆");
                    _starsLabel.color = new Color(1f, 0.86f, 0.22f);
                }
                else
                {
                    _starsLabel.text = model.IsCurrent ? "PLAY" : "OPEN";
                    _starsLabel.color = new Color(0.75f, 0.96f, 1f);
                }
            }

            if (_badgeLabel != null)
            {
                if (model.IsMilestone)
                    _badgeLabel.text = model.MilestoneClaimed ? "CHEST OK" : "CHEST";
                else
                    _badgeLabel.text = string.Empty;
            }

            if (_button != null)
                _button.interactable = model.Unlocked;
        }

        public void OnRecycled() => _model = null;
    }
}
