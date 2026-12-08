using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Demo.MatchPuzzle
{
    public sealed partial class PuzzleBoardEngine
    {
        /// <summary>
        /// Drops existing tiles downward and refills empty top slots, returning animation fall tracks.
        /// </summary>
        public List<FallMoveInfo> CollapseAndRefill()
        {
            SyncGridToCells();
            var moves = new List<FallMoveInfo>(32);

            for (int c = 0; c < Size; c++)
            {
                int writeRow = Size - 1;
                for (int r = Size - 1; r >= 0; r--)
                {
                    if (!Cells[r, c].IsEmpty)
                    {
                        if (writeRow != r)
                        {
                            byte destIce = Cells[writeRow, c].IceHp;
                            byte srcIce = Cells[r, c].IceHp;

                            var moving = Cells[r, c];
                            moving.IceHp = destIce;
                            Cells[writeRow, c] = moving;

                            Cells[r, c] = new TileCell
                            {
                                TileId = 0,
                                Color = -1,
                                Special = SpecialTileType.None,
                                IceHp = srcIce
                            };

                            moves.Add(new FallMoveInfo(moving.TileId, r, c, writeRow, c, false, moving.Color, moving.Special));
                        }
                        writeRow--;
                    }
                }

                int spawnOffset = 1;
                for (int r = writeRow; r >= 0; r--)
                {
                    int newColor = _rng.Next(0, ColorCount);
                    int id = _nextTileId++;
                    byte existingIce = Cells[r, c].IceHp;
                    Cells[r, c] = new TileCell
                    {
                        TileId = id,
                        Color = newColor,
                        Special = SpecialTileType.None,
                        IceHp = existingIce
                    };
                    moves.Add(new FallMoveInfo(id, -spawnOffset, c, r, c, true, newColor, SpecialTileType.None));
                    spawnOffset++;
                }
            }

            SyncCellsToGrid();
            return moves;
        }

        /// <summary>
        /// Legacy helper preserved for backward compatibility with direct tests.
        /// </summary>
        public void ClearAndCollapse(List<(int Row, int Col)> matches)
        {
            SyncGridToCells();
            var toClear = new HashSet<GridPos>();
            for (int i = 0; i < matches.Count; i++)
            {
                if (IsInBounds(matches[i].Row, matches[i].Col))
                    toClear.Add(new GridPos(matches[i].Row, matches[i].Col));
            }
            var dummy = new BoardStepResult();
            ApplyStepClearsAndIce(dummy, toClear, null, toClear, 1, 0);
            CollapseAndRefill();
        }

        /// <summary>
        /// Scans every adjacent pair to find the highest-priority valid move (Special combos &gt; Match-5 &gt; L/T &gt; Match-4 &gt; Ice &gt; Match-3).
        /// Returns false if the board is in Deadlock (0 valid moves).
        /// </summary>
        public bool FindBestValidMove(out int bestR1, out int bestC1, out int bestR2, out int bestC2)
        {
            SyncGridToCells();
            bestR1 = bestC1 = bestR2 = bestC2 = -1;
            int bestScore = int.MinValue;

            for (int r = 0; r < Size; r++)
            {
                for (int c = 0; c < Size; c++)
                {
                    if (c + 1 < Size)
                        EvaluateCandidateSwap(r, c, r, c + 1, ref bestScore, ref bestR1, ref bestC1, ref bestR2, ref bestC2);
                    if (r + 1 < Size)
                        EvaluateCandidateSwap(r, c, r + 1, c, ref bestScore, ref bestR1, ref bestC1, ref bestR2, ref bestC2);
                }
            }

            return bestScore > int.MinValue;
        }

        /// <summary>
        /// Fisher-Yates shuffles all normal gems while preserving Ice and Specials,
        /// guaranteeing 0 immediate matches and &gt;= 1 valid move.
        /// </summary>
        public void AutoShuffle()
        {
            SyncGridToCells();
            var normalCoords = new List<GridPos>(Size * Size);
            var colors = new List<int>(Size * Size);

            for (int r = 0; r < Size; r++)
            {
                for (int c = 0; c < Size; c++)
                {
                    if (!Cells[r, c].IsSpecial && Cells[r, c].Color >= 0)
                    {
                        normalCoords.Add(new GridPos(r, c));
                        colors.Add(Cells[r, c].Color);
                    }
                }
            }

            if (normalCoords.Count >= 3)
            {
                for (int attempt = 0; attempt < 25; attempt++)
                {
                    // Fisher-Yates shuffle
                    for (int i = colors.Count - 1; i > 0; i--)
                    {
                        int j = _rng.Next(0, i + 1);
                        (colors[i], colors[j]) = (colors[j], colors[i]);
                    }

                    for (int i = 0; i < normalCoords.Count; i++)
                    {
                        var p = normalCoords[i];
                        Cells[p.Row, p.Col].Color = colors[i];
                    }
                    SyncCellsToGrid();

                    if (FindAllMatches().Count == 0 && FindBestValidMove(out _, out _, out _, out _))
                        return;
                }

                // Deterministic guaranteed fallback: build a 1-swap-away match pattern without auto-matching
                ForceGuaranteedValidMove();
            }
            SyncCellsToGrid();
        }

        private void EvaluateCandidateSwap(
            int r1, int c1, int r2, int c2,
            ref int bestScore, ref int bestR1, ref int bestC1, ref int bestR2, ref int bestC2)
        {
            var a = Cells[r1, c1];
            var b = Cells[r2, c2];
            if (a.IsEmpty || b.IsEmpty) return;

            int score = int.MinValue;

            if (a.Special == SpecialTileType.Rainbow && b.Special == SpecialTileType.Rainbow)
                score = 120;
            else if (a.IsSpecial && b.IsSpecial)
                score = 100;
            else if (a.Special == SpecialTileType.Rainbow || b.Special == SpecialTileType.Rainbow)
                score = 90;
            else if (a.Color != b.Color)
            {
                // Temporarily swap colors in Cells to check local runs O(1)
                (Cells[r1, c1].Color, Cells[r2, c2].Color) = (b.Color, a.Color);

                int runA = MaxLocalRunScore(r1, c1, out bool hitsIceA);
                int runB = MaxLocalRunScore(r2, c2, out bool hitsIceB);
                int maxRun = Mathf.Max(runA, runB);

                // Restore immediately
                (Cells[r1, c1].Color, Cells[r2, c2].Color) = (a.Color, b.Color);

                if (maxRun > 0)
                    score = maxRun + ((hitsIceA || hitsIceB) ? 30 : 0);
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestR1 = r1;
                bestC1 = c1;
                bestR2 = r2;
                bestC2 = c2;
            }
        }

        private int MaxLocalRunScore(int r, int c, out bool hitsIce)
        {
            hitsIce = false;
            int color = Cells[r, c].Color;
            if (color < 0) return 0;

            int hCount = 1;
            int left = c - 1;
            while (left >= 0 && Cells[r, left].Color == color) { hCount++; left--; }
            int right = c + 1;
            while (right < Size && Cells[r, right].Color == color) { hCount++; right++; }

            int vCount = 1;
            int up = r - 1;
            while (up >= 0 && Cells[up, c].Color == color) { vCount++; up--; }
            int down = r + 1;
            while (down < Size && Cells[down, c].Color == color) { vCount++; down++; }

            if (hCount < 3 && vCount < 3) return 0;

            if (Cells[r, c].IceHp > 0) hitsIce = true;
            if (hCount >= 3)
            {
                for (int k = left + 1; k < right; k++)
                    if (Cells[r, k].IceHp > 0) { hitsIce = true; break; }
            }
            if (vCount >= 3 && !hitsIce)
            {
                for (int k = up + 1; k < down; k++)
                    if (Cells[k, c].IceHp > 0) { hitsIce = true; break; }
            }

            if (hCount >= 5 || vCount >= 5) return 80;
            if (hCount >= 3 && vCount >= 3) return 65;
            if (hCount == 4 || vCount == 4) return 50;
            return 10;
        }

        private void ForceGuaranteedValidMove()
        {
            // Regenerate all non-special cells cleanly without initial matches
            for (int r = 0; r < Size; r++)
            {
                for (int c = 0; c < Size; c++)
                {
                    if (Cells[r, c].IsSpecial) continue;
                    int color;
                    do
                    {
                        color = _rng.Next(0, ColorCount);
                    } while (CausesInitialMatch(r, c, color));
                    Cells[r, c].Color = color;
                    Grid[r, c] = color;
                }
            }

            if (FindBestValidMove(out _, out _, out _, out _)) return;

            // Force a classic 1-swap-away horizontal match at (0,0), (0,1), (1,2)
            int targetColor = 0;
            int altColor = 1 % ColorCount;
            if (!Cells[0, 0].IsSpecial && !Cells[0, 1].IsSpecial && !Cells[0, 2].IsSpecial && !Cells[1, 2].IsSpecial)
            {
                Cells[0, 0].Color = targetColor;
                Cells[0, 1].Color = targetColor;
                Cells[0, 2].Color = altColor;
                Cells[1, 2].Color = targetColor;
                if (Size > 3 && Cells[0, 3].Color == targetColor && !Cells[0, 3].IsSpecial)
                    Cells[0, 3].Color = (targetColor + 2) % ColorCount;
            }
        }
    }
}
