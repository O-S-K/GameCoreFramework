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
    // 4. TAB SCOREBOARD OVERLAY VIEW + PRESENTER
    // =========================================================================
    public sealed class FpsScoreboardView : UIViewBase
    {
        [SerializeField] private Text _headerText;
        [SerializeField] private Text _rowsText;
        [SerializeField] private Text _footerText;
        private readonly StringBuilder _sb = new(512);

        public void BuildProceduralLayout(Sprite panelSprite = null)
        {
            FpsUiBuilderUtil.EnsureStretchRoot(gameObject);
            var font = FpsUiBuilderUtil.GetBuiltinFont();

            var card = FpsUiBuilderUtil.CreatePanel(transform, "ScoreboardCard", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(720f, 380f), new Color(0.05f, 0.08f, 0.12f, 0.9f), panelSprite);
            _headerText = FpsUiBuilderUtil.CreateLabel(card.transform, "Header", font, 24, TextAnchor.UpperCenter, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -16f), new Vector2(-32f, 36f), new Color(1f, 0.84f, 0.25f), "SECTOR-09 TACTICAL SCOREBOARD", FontStyle.Bold);
            _rowsText = FpsUiBuilderUtil.CreateLabel(card.transform, "Rows", font, 18, TextAnchor.UpperLeft, new Vector2(0f, 0.16f), new Vector2(1f, 0.84f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(-48f, 0f), Color.white, string.Empty);
            _footerText = FpsUiBuilderUtil.CreateLabel(card.transform, "Footer", font, 14, TextAnchor.LowerCenter, new Vector2(0f, 0f), new Vector2(1f, 0.15f), new Vector2(0.5f, 0f), new Vector2(0f, 12f), new Vector2(-32f, 0f), new Color(0.65f, 0.85f, 0.98f), "Career Stats", FontStyle.Bold);
        }

        public void RenderTable(int roundNum, int playerScore, int botScore, IReadOnlyList<FpsScoreboardRow> rows, FpsCareerSaveData career)
        {
            if (_headerText != null)
                _headerText.text = $"ROUND {roundNum}   —   YOU {playerScore}  vs  {botScore} BOT SQUAD";

            if (_rowsText != null)
            {
                _sb.Clear();
                _sb.AppendLine("OPERATOR                 STATUS        KILLS    DEATHS    SCORE");
                _sb.AppendLine("----------------------------------------------------------------");
                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    string status = r.IsAlive ? "ALIVE" : "KIA  ";
                    _sb.AppendFormat("{0,-24} {1,-13} {2,-8} {3,-9} {4}\n", r.Name, status, r.Kills, r.Deaths, r.Score);
                }
                _rowsText.text = _sb.ToString();
            }

            if (_footerText != null && career != null)
            {
                _footerText.text = $"CAREER TOTAL: {career.TotalKills} Kills | {career.TotalHeadshots} Headshots ({career.GetHeadshotPercent():0}%) | Accuracy: {career.GetAccuracyPercent():0}% | Rounds Won: {career.RoundsWon}";
            }
        }
    }
}
