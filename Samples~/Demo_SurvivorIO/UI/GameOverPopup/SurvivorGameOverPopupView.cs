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
    public sealed class SurvivorGameOverPopupView : UIViewBase, IBackHandler
    {
        [SerializeField] private Text _headerText;
        [SerializeField] private Text _recordBadgeText;
        [SerializeField] private Text _summaryText;
        [SerializeField] private Button _retryButton;

        public event Action OnRetryClicked;

        private bool _listenersBound;

        private void Awake() => BindListeners();

        private void BindListeners()
        {
            if (_listenersBound || _retryButton == null) return;
            _retryButton.onClick.AddListener(() => OnRetryClicked?.Invoke());
            _listenersBound = true;
        }

        public bool HandleBack() => true;

        public void BuildProceduralLayout() => BuildProceduralLayout(null);

        public void BuildProceduralLayout(Sprite panelSprite)
        {
            SurvivorUiHelpers.EnsureStretchRect(gameObject);
            var dim = gameObject.GetComponent<Image>();
            if (dim == null) dim = gameObject.AddComponent<Image>();
            dim.color = new Color(0.03f, 0.02f, 0.06f, 0.85f);

            var panel = SurvivorUiHelpers.CreatePanel(transform, "SummaryCard", new Color(0.11f, 0.13f, 0.20f, 0.98f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(560f, 420f), panelSprite, raycast: true);
            _headerText = SurvivorUiHelpers.CreateLabel(panel.transform, "Header", "RUN COMPLETE", 36, TextAnchor.MiddleCenter, new Color(1f, 0.36f, 0.34f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -26f), new Vector2(-40f, 52f), FontStyle.Bold);
            _recordBadgeText = SurvivorUiHelpers.CreateLabel(panel.transform, "RecordBadge", "NEW RECORD!", 20, TextAnchor.MiddleCenter, new Color(1f, 0.86f, 0.22f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -82f), new Vector2(-40f, 32f), FontStyle.Bold);
            _summaryText = SurvivorUiHelpers.CreateLabel(panel.transform, "SummaryBody", "", 22, TextAnchor.MiddleCenter, Color.white, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), new Vector2(0f, -10f), new Vector2(-60f, -200f), FontStyle.Bold);
            _retryButton = SurvivorUiHelpers.CreateButton(panel.transform, "RetryBtn", "RETRY RUN", new Color(0.20f, 0.74f, 0.38f, 1f), Color.white, new Vector2(0.5f, 0f), new Vector2(0f, 48f), new Vector2(260f, 54f), out _, panelSprite, 22);

            BindListeners();
        }

        public void Render(SurvivorGameOverModel m)
        {
            if (m == null) return;
            if (_headerText != null)
            {
                _headerText.text = m.IsVictory ? "VICTORY!" : "DEFEATED";
                _headerText.color = m.IsVictory ? new Color(1f, 0.86f, 0.22f) : new Color(1f, 0.36f, 0.34f);
            }
            if (_recordBadgeText != null)
                _recordBadgeText.gameObject.SetActive(m.IsNewRecord);

            if (_summaryText != null)
            {
                _summaryText.text =
                    $"SURVIVAL TIME:   {SurvivorUiHelpers.FormatTime(m.ElapsedSeconds)}\n" +
                    $"WAVE REACHED:    {m.Wave}\n" +
                    $"TOTAL KILLS:     {m.Kills}\n" +
                    $"GOLD EARNED:     +{m.GoldEarned} G\n" +
                    $"META GOLD BANK:  {m.TotalGold} G";
            }
        }
    }
}
