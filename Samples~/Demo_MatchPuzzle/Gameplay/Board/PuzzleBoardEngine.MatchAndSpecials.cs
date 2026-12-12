using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Demo.MatchPuzzle
{
    public sealed partial class PuzzleBoardEngine
    {
        /// <summary>
        /// Detonates the entire board in a fiery + electric Supernova blast (used for high-combo fever or stress testing).
        /// </summary>
        public BoardStepResult TriggerBoardSupernovaStep(int comboIndex = 4)
        {
            SyncGridToCells();
            var center = new GridPos(Size / 2, Size / 2);
            var step = new BoardStepResult
            {
                ComboIndex = Mathf.Max(4, comboIndex),
                WasSpecialCombo = true,
                ComboLabel = "SUPERNOVA! BOARD EXPLOSION!",
                CenterPos = center
            };

            step.TriggeredSpecials.Add(new TriggeredSpecialInfo(center, SpecialTileType.Rainbow));
            step.TriggeredSpecials.Add(new TriggeredSpecialInfo(center, SpecialTileType.Bomb));
            step.TriggeredSpecials.Add(new TriggeredSpecialInfo(center, SpecialTileType.StripedH));
            step.TriggeredSpecials.Add(new TriggeredSpecialInfo(center, SpecialTileType.StripedV));

            var toClear = new HashSet<GridPos>();
            for (int r = 0; r < Size; r++)
            {
                for (int c = 0; c < Size; c++)
                    toClear.Add(new GridPos(r, c));
            }

            ApplyStepClearsAndIce(step, toClear, null, null, step.ComboIndex, baseBonus: 800);
            return step;
        }

        public List<(int Row, int Col)> FindAllMatches()
        {
            SyncGridToCells();
            var matched = new bool[Size, Size];

            // Horizontal runs
            for (int r = 0; r < Size; r++)
            {
                int run = 1;
                for (int c = 1; c < Size; c++)
                {
                    if (Cells[r, c].Color >= 0 && Cells[r, c].Color == Cells[r, c - 1].Color)
                    {
                        run++;
                    }
                    else
                    {
                        if (run >= 3)
                            for (int k = 0; k < run; k++) matched[r, c - 1 - k] = true;
                        run = 1;
                    }
                }
                if (run >= 3)
                    for (int k = 0; k < run; k++) matched[r, Size - 1 - k] = true;
            }

            // Vertical runs
            for (int c = 0; c < Size; c++)
            {
                int run = 1;
                for (int r = 1; r < Size; r++)
                {
                    if (Cells[r, c].Color >= 0 && Cells[r, c].Color == Cells[r - 1, c].Color)
                    {
                        run++;
                    }
                    else
                    {
                        if (run >= 3)
                            for (int k = 0; k < run; k++) matched[r - 1 - k, c] = true;
                        run = 1;
                    }
                }
                if (run >= 3)
                    for (int k = 0; k < run; k++) matched[Size - 1 - k, c] = true;
            }

            var result = new List<(int, int)>();
            for (int r = 0; r < Size; r++)
                for (int c = 0; c < Size; c++)
                    if (matched[r, c]) result.Add((r, c));

            return result;
        }

        /// <summary>
        /// Resolves a direct Special x Special (or Rainbow + Gem) swap at (r1, c1) &lt;-&gt; (r2, c2).
        /// Call AFTER Swap(r1, c1, r2, c2) so the swapped gems sit at their target cells.
        /// </summary>
        public BoardStepResult ResolveSpecialComboStep(int r1, int c1, int r2, int c2, int comboIndex)
        {
            SyncGridToCells();
            var step = new BoardStepResult
            {
                ComboIndex = Mathf.Max(1, comboIndex),
                WasSpecialCombo = true,
                CenterPos = new GridPos(r2, c2)
            };

            var cellA = Cells[r1, c1];
            var cellB = Cells[r2, c2];
            var toClear = new HashSet<GridPos>();
            var triggered = new HashSet<GridPos>();
            var chainQueue = new Queue<(GridPos Pos, SpecialTileType Special)>();

            var posA = new GridPos(r1, c1);
            var posB = new GridPos(r2, c2);
            toClear.Add(posA);
            toClear.Add(posB);
            triggered.Add(posA);
            triggered.Add(posB);

            int baseBonus = 250;

            bool aRainbow = cellA.Special == SpecialTileType.Rainbow;
            bool bRainbow = cellB.Special == SpecialTileType.Rainbow;
            bool aStriped = cellA.Special == SpecialTileType.StripedH || cellA.Special == SpecialTileType.StripedV;
            bool bStriped = cellB.Special == SpecialTileType.StripedH || cellB.Special == SpecialTileType.StripedV;
            bool aBomb = cellA.Special == SpecialTileType.Bomb;
            bool bBomb = cellB.Special == SpecialTileType.Bomb;

            if (aRainbow && bRainbow)
            {
                // Rainbow + Rainbow -> FULL BOARD WIPE!
                step.ComboLabel = "RAINBOW NOVA! BOARD WIPE!";
                baseBonus = 1000;
                step.TriggeredSpecials.Add(new TriggeredSpecialInfo(posB, SpecialTileType.Rainbow));
                for (int r = 0; r < Size; r++)
                {
                    for (int c = 0; c < Size; c++)
                    {
                        var p = new GridPos(r, c);
                        toClear.Add(p);
                        if (Cells[r, c].IsSpecial && triggered.Add(p))
                            step.TriggeredSpecials.Add(new TriggeredSpecialInfo(p, Cells[r, c].Special));
                    }
                }
            }
            else if (aRainbow || bRainbow)
            {
                var other = aRainbow ? cellB : cellA;
                var rainbowPos = aRainbow ? posA : posB;
                int targetColor = other.Color >= 0 ? other.Color : FindMostAbundantColor();
                step.TriggeredSpecials.Add(new TriggeredSpecialInfo(rainbowPos, SpecialTileType.Rainbow));

                if (other.IsSpecial && other.Special != SpecialTileType.Rainbow)
                {
                    // Rainbow + Special -> Convert all gems of that color into Specials and trigger all!
                    bool makeStriped = other.Special == SpecialTileType.StripedH || other.Special == SpecialTileType.StripedV;
                    step.ComboLabel = makeStriped ? "RAINBOW x STRIPED STORM!" : "RAINBOW x BOMB FRENZY!";
                    baseBonus = 600;

                    for (int r = 0; r < Size; r++)
                    {
                        for (int c = 0; c < Size; c++)
                        {
                            if (Cells[r, c].Color != targetColor) continue;
                            var p = new GridPos(r, c);
                            SpecialTileType converted = makeStriped
                                ? ((r + c) % 2 == 0 ? SpecialTileType.StripedH : SpecialTileType.StripedV)
                                : SpecialTileType.Bomb;
                            Cells[r, c].Special = converted;
                            toClear.Add(p);
                            if (triggered.Add(p))
                                chainQueue.Enqueue((p, converted));
                        }
                    }
                }
                else
                {
                    // Rainbow + Normal Gem -> Clear all gems of that color
                    step.ComboLabel = "COLOR BLAST!";
                    baseBonus = 350;

                    for (int r = 0; r < Size; r++)
                    {
                        for (int c = 0; c < Size; c++)
                        {
                            if (Cells[r, c].Color != targetColor) continue;
                            var p = new GridPos(r, c);
                            toClear.Add(p);
                            if (Cells[r, c].IsSpecial && triggered.Add(p))
                                chainQueue.Enqueue((p, Cells[r, c].Special));
                        }
                    }
                }
            }
            else if (aStriped && bStriped)
            {
                // Striped + Striped -> Full Row + Full Col Cross
                step.ComboLabel = "CROSS BLAST!";
                baseBonus = 250;
                step.TriggeredSpecials.Add(new TriggeredSpecialInfo(posB, SpecialTileType.StripedH));
                step.TriggeredSpecials.Add(new TriggeredSpecialInfo(posB, SpecialTileType.StripedV));
                MarkRow(r2, toClear, triggered, chainQueue);
                MarkCol(c2, toClear, triggered, chainQueue);
            }
            else if ((aStriped && bBomb) || (aBomb && bStriped))
            {
                // Striped + Bomb -> Giant 3-row + 3-col Cross
                step.ComboLabel = "GIANT 3x3 LASER CROSS!";
                baseBonus = 450;
                step.TriggeredSpecials.Add(new TriggeredSpecialInfo(posB, SpecialTileType.Bomb));
                step.TriggeredSpecials.Add(new TriggeredSpecialInfo(posB, SpecialTileType.StripedH));
                step.TriggeredSpecials.Add(new TriggeredSpecialInfo(posB, SpecialTileType.StripedV));
                for (int dr = -1; dr <= 1; dr++)
                    if (r2 + dr >= 0 && r2 + dr < Size) MarkRow(r2 + dr, toClear, triggered, chainQueue);
                for (int dc = -1; dc <= 1; dc++)
                    if (c2 + dc >= 0 && c2 + dc < Size) MarkCol(c2 + dc, toClear, triggered, chainQueue);
            }
            else if (aBomb && bBomb)
            {
                // Bomb + Bomb -> 5x5 Mega Blast
                step.ComboLabel = "5x5 MEGA BLAST!";
                baseBonus = 500;
                step.TriggeredSpecials.Add(new TriggeredSpecialInfo(posB, SpecialTileType.Bomb));
                MarkArea(r2, c2, radius: 2, toClear, triggered, chainQueue);
            }

            ProcessChainQueue(chainQueue, toClear, triggered, step);
            ApplyStepClearsAndIce(step, toClear, null, null, comboIndex, baseBonus);
            return step;
        }

        /// <summary>
        /// Resolves all current Match-3/4/5/L/T groups, creates Specials, triggers chain-reaction BFS,
        /// damages Ice on cleared + adjacent matched cells, and computes score (does NOT collapse yet so View can animate Pop).
        /// </summary>
        public BoardStepResult ResolveMatchesStep(int swapR1, int swapC1, int swapR2, int swapC2, int comboIndex)
        {
            SyncGridToCells();
            var step = new BoardStepResult
            {
                ComboIndex = Mathf.Max(1, comboIndex)
            };

            var hRuns = new List<List<GridPos>>();
            var vRuns = new List<List<GridPos>>();
            var cellToRunIndices = new Dictionary<GridPos, List<(bool IsH, int Idx)>>();

            // 1. Horizontal runs
            for (int r = 0; r < Size; r++)
            {
                int c = 0;
                while (c < Size)
                {
                    int color = Cells[r, c].Color;
                    if (color < 0) { c++; continue; }
                    int end = c + 1;
                    while (end < Size && Cells[r, end].Color == color) end++;
                    if (end - c >= 3)
                    {
                        int idx = hRuns.Count;
                        var run = new List<GridPos>(end - c);
                        for (int k = c; k < end; k++)
                        {
                            var p = new GridPos(r, k);
                            run.Add(p);
                            RegisterRunCell(cellToRunIndices, p, true, idx);
                        }
                        hRuns.Add(run);
                    }
                    c = end;
                }
            }

            // 2. Vertical runs
            for (int c = 0; c < Size; c++)
            {
                int r = 0;
                while (r < Size)
                {
                    int color = Cells[r, c].Color;
                    if (color < 0) { r++; continue; }
                    int end = r + 1;
                    while (end < Size && Cells[end, c].Color == color) end++;
                    if (end - r >= 3)
                    {
                        int idx = vRuns.Count;
                        var run = new List<GridPos>(end - r);
                        for (int k = r; k < end; k++)
                        {
                            var p = new GridPos(k, c);
                            run.Add(p);
                            RegisterRunCell(cellToRunIndices, p, false, idx);
                        }
                        vRuns.Add(run);
                    }
                    r = end;
                }
            }

            if (hRuns.Count == 0 && vRuns.Count == 0)
                return step;

            // 3. Connected Match Groups (BFS over shared cells of same color)
            var visitedH = new bool[hRuns.Count];
            var visitedV = new bool[vRuns.Count];
            var directMatchedCells = new HashSet<GridPos>();
            var toClear = new HashSet<GridPos>();
            var newlySpawnedAnchors = new HashSet<GridPos>();
            var triggered = new HashSet<GridPos>();
            var chainQueue = new Queue<(GridPos Pos, SpecialTileType Special)>();

            bool horizontalSwap = swapR1 >= 0 && swapR2 >= 0 && swapR1 == swapR2;

            void ProcessComponent(bool startIsH, int startIdx)
            {
                var q = new Queue<(bool IsH, int Idx)>();
                var groupCells = new HashSet<GridPos>();
                int maxH = 0;
                int maxV = 0;
                bool hasIntersection = false;
                GridPos intersectionPos = default;
                int groupColor = -1;

                q.Enqueue((startIsH, startIdx));
                if (startIsH) visitedH[startIdx] = true;
                else visitedV[startIdx] = true;

                while (q.Count > 0)
                {
                    var cur = q.Dequeue();
                    var run = cur.IsH ? hRuns[cur.Idx] : vRuns[cur.Idx];
                    if (cur.IsH && run.Count > maxH) maxH = run.Count;
                    if (!cur.IsH && run.Count > maxV) maxV = run.Count;

                    for (int i = 0; i < run.Count; i++)
                    {
                        var p = run[i];
                        if (groupColor < 0) groupColor = Cells[p.Row, p.Col].Color;
                        groupCells.Add(p);

                        if (cellToRunIndices.TryGetValue(p, out var linked))
                        {
                            bool hasHHere = false;
                            bool hasVHere = false;
                            for (int j = 0; j < linked.Count; j++)
                            {
                                var l = linked[j];
                                if (l.IsH) hasHHere = true;
                                else hasVHere = true;

                                if (l.IsH && !visitedH[l.Idx])
                                {
                                    visitedH[l.Idx] = true;
                                    q.Enqueue(l);
                                }
                                else if (!l.IsH && !visitedV[l.Idx])
                                {
                                    visitedV[l.Idx] = true;
                                    q.Enqueue(l);
                                }
                            }
                            if (hasHHere && hasVHere && !hasIntersection)
                            {
                                hasIntersection = true;
                                intersectionPos = p;
                            }
                        }
                    }
                }

                // Classify special spawn
                SpecialTileType spawnType = SpecialTileType.None;
                if (maxH >= 5 || maxV >= 5)
                {
                    spawnType = SpecialTileType.Rainbow;
                }
                else if (maxH >= 3 && maxV >= 3)
                {
                    spawnType = SpecialTileType.Bomb;
                }
                else if (maxH == 4 || maxV == 4)
                {
                    if (swapR1 >= 0 && swapR2 >= 0)
                        spawnType = horizontalSwap ? SpecialTileType.StripedV : SpecialTileType.StripedH;
                    else
                        spawnType = maxH == 4 ? SpecialTileType.StripedV : SpecialTileType.StripedH;
                }

                GridPos anchor = default;
                if (spawnType != SpecialTileType.None)
                {
                    var swapDest = new GridPos(swapR2, swapC2);
                    var swapSrc = new GridPos(swapR1, swapC1);
                    if (swapR2 >= 0 && groupCells.Contains(swapDest))
                        anchor = swapDest;
                    else if (swapR1 >= 0 && groupCells.Contains(swapSrc))
                        anchor = swapSrc;
                    else if (hasIntersection)
                        anchor = intersectionPos;
                    else
                    {
                        int count = 0;
                        int targetMid = groupCells.Count / 2;
                        foreach (var gc in groupCells)
                        {
                            anchor = gc;
                            if (count++ >= targetMid) break;
                        }
                    }

                    int spawnColor = spawnType == SpecialTileType.Rainbow ? -1 : groupColor;
                    step.SpawnedSpecials.Add(new SpecialSpawnInfo(anchor, spawnColor, spawnType));
                    newlySpawnedAnchors.Add(anchor);
                }

                foreach (var p in groupCells)
                {
                    directMatchedCells.Add(p);
                    toClear.Add(p);
                    if (Cells[p.Row, p.Col].IsSpecial && triggered.Add(p))
                        chainQueue.Enqueue((p, Cells[p.Row, p.Col].Special));
                }
            }

            for (int i = 0; i < hRuns.Count; i++)
                if (!visitedH[i]) ProcessComponent(true, i);
            for (int i = 0; i < vRuns.Count; i++)
                if (!visitedV[i]) ProcessComponent(false, i);

            // 4. Expand BFS Special Chain Reactions (infinite-loop-proof)
            ProcessChainQueue(chainQueue, toClear, triggered, step);

            // Compute visual center for floating combo banner
            if (toClear.Count > 0)
            {
                int sumR = 0, sumC = 0;
                foreach (var p in toClear) { sumR += p.Row; sumC += p.Col; }
                step.CenterPos = new GridPos(sumR / toClear.Count, sumC / toClear.Count);
            }

            if (step.SpawnedSpecials.Count > 0)
            {
                var sp = step.SpawnedSpecials[0].Special;
                step.ComboLabel = sp switch
                {
                    SpecialTileType.Rainbow => "RAINBOW CREATED!",
                    SpecialTileType.Bomb => "BOMB CREATED!",
                    SpecialTileType.StripedH or SpecialTileType.StripedV => "STRIPED CREATED!",
                    _ => string.Empty
                };
            }

            ApplyStepClearsAndIce(step, toClear, newlySpawnedAnchors, directMatchedCells, comboIndex, baseBonus: 0);
            return step;
        }

        /// <summary>
        /// Hammer booster: smashes target cell, damages its Ice, and triggers it if it is a Special!
        /// </summary>
        public BoardStepResult ApplyHammerStep(int row, int col)
        {
            SyncGridToCells();
            var step = new BoardStepResult
            {
                CenterPos = new GridPos(row, col),
                ComboLabel = "HAMMER SMASH!"
            };
            if (!IsInBounds(row, col)) return step;

            var pos = new GridPos(row, col);
            var toClear = new HashSet<GridPos> { pos };
            var triggered = new HashSet<GridPos>();
            var chainQueue = new Queue<(GridPos Pos, SpecialTileType Special)>();

            if (Cells[row, col].IsSpecial && triggered.Add(pos))
                chainQueue.Enqueue((pos, Cells[row, col].Special));

            ProcessChainQueue(chainQueue, toClear, triggered, step);
            ApplyStepClearsAndIce(step, toClear, null, null, comboIndex: 1, baseBonus: 120);
            return step;
        }

        private void ProcessChainQueue(
            Queue<(GridPos Pos, SpecialTileType Special)> chainQueue,
            HashSet<GridPos> toClear,
            HashSet<GridPos> triggered,
            BoardStepResult step)
        {
            while (chainQueue.Count > 0)
            {
                var (pos, sp) = chainQueue.Dequeue();
                step.TriggeredSpecials.Add(new TriggeredSpecialInfo(pos, sp));

                switch (sp)
                {
                    case SpecialTileType.StripedH:
                        MarkRow(pos.Row, toClear, triggered, chainQueue);
                        break;

                    case SpecialTileType.StripedV:
                        MarkCol(pos.Col, toClear, triggered, chainQueue);
                        break;

                    case SpecialTileType.Bomb:
                        MarkArea(pos.Row, pos.Col, radius: 1, toClear, triggered, chainQueue);
                        break;

                    case SpecialTileType.Rainbow:
                        int bestColor = FindMostAbundantColor();
                        for (int r = 0; r < Size; r++)
                        {
                            for (int c = 0; c < Size; c++)
                            {
                                if (Cells[r, c].Color != bestColor) continue;
                                var p = new GridPos(r, c);
                                toClear.Add(p);
                                if (Cells[r, c].IsSpecial && triggered.Add(p))
                                    chainQueue.Enqueue((p, Cells[r, c].Special));
                            }
                        }
                        break;
                }
            }
        }

        private void MarkRow(
            int row,
            HashSet<GridPos> toClear,
            HashSet<GridPos> triggered,
            Queue<(GridPos Pos, SpecialTileType Special)> chainQueue)
        {
            if (row < 0 || row >= Size) return;
            for (int c = 0; c < Size; c++)
            {
                var p = new GridPos(row, c);
                toClear.Add(p);
                if (Cells[row, c].IsSpecial && triggered.Add(p))
                    chainQueue.Enqueue((p, Cells[row, c].Special));
            }
        }

        private void MarkCol(
            int col,
            HashSet<GridPos> toClear,
            HashSet<GridPos> triggered,
            Queue<(GridPos Pos, SpecialTileType Special)> chainQueue)
        {
            if (col < 0 || col >= Size) return;
            for (int r = 0; r < Size; r++)
            {
                var p = new GridPos(r, col);
                toClear.Add(p);
                if (Cells[r, col].IsSpecial && triggered.Add(p))
                    chainQueue.Enqueue((p, Cells[r, col].Special));
            }
        }

        private void MarkArea(
            int centerR,
            int centerC,
            int radius,
            HashSet<GridPos> toClear,
            HashSet<GridPos> triggered,
            Queue<(GridPos Pos, SpecialTileType Special)> chainQueue)
        {
            int rMin = Mathf.Max(0, centerR - radius);
            int rMax = Mathf.Min(Size - 1, centerR + radius);
            int cMin = Mathf.Max(0, centerC - radius);
            int cMax = Mathf.Min(Size - 1, centerC + radius);

            for (int r = rMin; r <= rMax; r++)
            {
                for (int c = cMin; c <= cMax; c++)
                {
                    var p = new GridPos(r, c);
                    toClear.Add(p);
                    if (Cells[r, c].IsSpecial && triggered.Add(p))
                        chainQueue.Enqueue((p, Cells[r, c].Special));
                }
            }
        }

        private void ApplyStepClearsAndIce(
            BoardStepResult step,
            HashSet<GridPos> toClear,
            HashSet<GridPos> newlySpawnedAnchors,
            HashSet<GridPos> directMatchedCells,
            int comboIndex,
            int baseBonus)
        {
            var iceDamagedSet = new HashSet<GridPos>();
            int normalCleared = 0;
            int specialCleared = 0;

            foreach (var p in toClear)
            {
                step.ClearedCells.Add(p);
                iceDamagedSet.Add(p);

                if (Cells[p.Row, p.Col].IsSpecial) specialCleared++;
                else normalCleared++;

                if (newlySpawnedAnchors != null && newlySpawnedAnchors.Contains(p))
                    continue;

                byte keepIce = Cells[p.Row, p.Col].IceHp;
                Cells[p.Row, p.Col] = new TileCell
                {
                    TileId = 0,
                    Color = -1,
                    Special = SpecialTileType.None,
                    IceHp = keepIce
                };
            }

            // Place newly spawned Specials at their anchor cells (immune to destruction on spawn step)
            for (int i = 0; i < step.SpawnedSpecials.Count; i++)
            {
                var sp = step.SpawnedSpecials[i];
                byte keepIce = Cells[sp.Pos.Row, sp.Pos.Col].IceHp;
                Cells[sp.Pos.Row, sp.Pos.Col] = new TileCell
                {
                    TileId = _nextTileId++,
                    Color = sp.Color,
                    Special = sp.Special,
                    IceHp = keepIce
                };
            }

            // Adjacent splash damage to Ice cells bordering matched cells
            if (directMatchedCells != null)
            {
                int[] dr = { -1, 1, 0, 0 };
                int[] dc = { 0, 0, -1, 1 };
                foreach (var p in directMatchedCells)
                {
                    for (int d = 0; d < 4; d++)
                    {
                        int nr = p.Row + dr[d];
                        int nc = p.Col + dc[d];
                        if (IsInBounds(nr, nc) && Cells[nr, nc].IceHp > 0)
                            iceDamagedSet.Add(new GridPos(nr, nc));
                    }
                }
            }

            int iceHits = 0;
            foreach (var p in iceDamagedSet)
            {
                if (Cells[p.Row, p.Col].IceHp > 0)
                {
                    Cells[p.Row, p.Col].IceHp--;
                    byte newHp = Cells[p.Row, p.Col].IceHp;
                    step.DamagedIceCells.Add(new IceDamageInfo(p, newHp));
                    iceHits++;
                    if (newHp == 0) step.IceBrokenCount++;
                }
            }

            RecountIce();
            SyncCellsToGrid();

            float mult = Mathf.Min(5.0f, 1.0f + 0.5f * Mathf.Max(0, comboIndex - 1));
            int rawScore = normalCleared * 35 + specialCleared * 60 + iceHits * 80 + baseBonus;
            step.ScoreGained = Mathf.RoundToInt(rawScore * mult);
        }

        private int FindMostAbundantColor()
        {
            int[] counts = new int[ColorCount];
            for (int r = 0; r < Size; r++)
            {
                for (int c = 0; c < Size; c++)
                {
                    int col = Cells[r, c].Color;
                    if (col >= 0 && col < ColorCount) counts[col]++;
                }
            }

            int best = 0;
            for (int i = 1; i < counts.Length; i++)
                if (counts[i] > counts[best]) best = i;
            return best;
        }

        private static void RegisterRunCell(
            Dictionary<GridPos, List<(bool IsH, int Idx)>> map,
            GridPos pos,
            bool isH,
            int idx)
        {
            if (!map.TryGetValue(pos, out var list))
            {
                list = new List<(bool, int)>(2);
                map[pos] = list;
            }
            list.Add((isH, idx));
        }
    }
}
