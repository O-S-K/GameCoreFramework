using System.Collections.Generic;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Demo.MatchPuzzle
{
    public sealed class PuzzleLevelRepository : IConfigRepository<int, PuzzleLevelConfig>
    {
        private static readonly string[] ChapterNames =
        {
            "Crystal Meadow",
            "Frost Cavern",
            "Prism Ruins",
            "Astral Spire",
            "Zenith Crown"
        };

        private readonly Dictionary<int, PuzzleLevelConfig> _levels = new(100);
        private readonly IDataTableService _dataService;

        public PuzzleLevelRepository(IDataTableService dataService = null)
        {
            _dataService = dataService;
            for (int i = 1; i <= 100; i++)
            {
                int chapterIdx = Mathf.Clamp((i - 1) / 20, 0, ChapterNames.Length - 1);
                int gridSize = i <= 40 ? 7 : 8;
                int colorCount = i <= 3 ? 4 : (i <= 25 ? 5 : 6);

                int targetScore = chapterIdx switch
                {
                    0 => 500 + i * 115,
                    1 => 1100 + i * 130,
                    2 => 1800 + i * 150,
                    3 => 2600 + i * 170,
                    _ => 3800 + i * 200
                };

                int maxMoves = chapterIdx switch
                {
                    0 => Mathf.Max(14, 19 - (i % 4)),
                    1 => Mathf.Max(15, 20 - (i % 5)),
                    2 => Mathf.Max(16, 22 - (i % 5)),
                    3 => Mathf.Max(16, 21 - (i % 4)),
                    _ => Mathf.Max(18, 24 - (i % 5))
                };

                var cfg = new PuzzleLevelConfig
                {
                    Id = i,
                    ChapterIndex = chapterIdx,
                    ChapterName = ChapterNames[chapterIdx],
                    GridSize = gridSize,
                    ColorCount = colorCount,
                    TargetScore = targetScore,
                    Star2Score = Mathf.RoundToInt(targetScore * 1.45f),
                    Star3Score = Mathf.RoundToInt(targetScore * 2.0f),
                    MaxMoves = maxMoves,
                    IceCells = BuildIcePattern(i, gridSize)
                };

                _levels[i] = cfg;
            }
        }

        public int Count => _levels.Count;

        public bool TryGet(int id, out PuzzleLevelConfig config)
        {
            if (!_levels.TryGetValue(id, out var baseCfg))
            {
                config = null;
                return false;
            }

            // Live overlay from baked CSV/Google Sheet DataTableSO (respects Core.Data.ActiveVariant for A/B tests!)
            if (_dataService != null &&
                _dataService.TryGetTable<PuzzleLevelBalanceTableSO>(out var balanceTable) &&
                balanceTable.TryGet(id, out var row, _dataService.ActiveVariant))
            {
                config = new PuzzleLevelConfig
                {
                    Id = baseCfg.Id,
                    ChapterIndex = baseCfg.ChapterIndex,
                    ChapterName = string.IsNullOrEmpty(row.ChapterName) ? baseCfg.ChapterName : row.ChapterName,
                    GridSize = row.GridSize,
                    ColorCount = row.ColorCount,
                    TargetScore = row.TargetScore,
                    Star2Score = Mathf.RoundToInt(row.TargetScore * 1.45f),
                    Star3Score = Mathf.RoundToInt(row.TargetScore * 2.0f),
                    MaxMoves = row.MaxMoves,
                    IceCells = BuildIcePattern(id, row.GridSize)
                };
                return true;
            }

            config = baseCfg;
            return true;
        }

        public PuzzleLevelConfig GetOrThrow(int id)
        {
            if (TryGet(id, out var cfg)) return cfg;
            throw new KeyNotFoundException($"Puzzle level {id} not found.");
        }

        public IReadOnlyCollection<PuzzleLevelConfig> GetAll() => _levels.Values;

        private static List<IceCellSpec> BuildIcePattern(int levelId, int size)
        {
            var list = new List<IceCellSpec>();
            if (levelId <= 1) return list; // Level 1 is pure score intro

            int mid = size / 2;
            int pattern = levelId % 5;
            bool allowThick = levelId >= 10;
            bool mostlyThick = levelId >= 50;

            int HpFor(int r, int c)
            {
                if (!allowThick) return 1;
                if (mostlyThick) return 2;
                return ((r + c) % 2 == 0) ? 2 : 1;
            }

            switch (pattern)
            {
                case 2: // Center diamond
                    AddIce(list, mid, mid, allowThick ? 2 : 1, size);
                    AddIce(list, mid - 1, mid, 1, size);
                    AddIce(list, mid + 1, mid, 1, size);
                    AddIce(list, mid, mid - 1, 1, size);
                    AddIce(list, mid, mid + 1, 1, size);
                    if (levelId >= 20)
                    {
                        AddIce(list, mid - 1, mid - 1, HpFor(mid - 1, mid - 1), size);
                        AddIce(list, mid - 1, mid + 1, HpFor(mid - 1, mid + 1), size);
                        AddIce(list, mid + 1, mid - 1, HpFor(mid + 1, mid - 1), size);
                        AddIce(list, mid + 1, mid + 1, HpFor(mid + 1, mid + 1), size);
                    }
                    break;

                case 3: // Twin vertical ice lanes
                    for (int r = 1; r < size - 1; r++)
                    {
                        AddIce(list, r, 1, HpFor(r, 1), size);
                        AddIce(list, r, size - 2, HpFor(r, size - 2), size);
                    }
                    break;

                case 4: // Four corners + center anchor
                    AddIce(list, 1, 1, HpFor(1, 1), size);
                    AddIce(list, 1, size - 2, HpFor(1, size - 2), size);
                    AddIce(list, size - 2, 1, HpFor(size - 2, 1), size);
                    AddIce(list, size - 2, size - 2, HpFor(size - 2, size - 2), size);
                    AddIce(list, mid, mid, allowThick ? 2 : 1, size);
                    if (levelId >= 15)
                    {
                        AddIce(list, 0, mid, 1, size);
                        AddIce(list, size - 1, mid, 1, size);
                    }
                    break;

                case 0: // Milestone boss fortress (every 5th level)
                    for (int r = 1; r < size - 1; r++)
                    {
                        for (int c = 1; c < size - 1; c++)
                        {
                            bool border = r == 1 || r == size - 2 || c == 1 || c == size - 2;
                            if (border)
                                AddIce(list, r, c, HpFor(r, c), size);
                        }
                    }
                    break;

                default: // Horizontal frost band
                    for (int c = 1; c < size - 1; c++)
                    {
                        AddIce(list, mid, c, HpFor(mid, c), size);
                        if (levelId >= 25)
                            AddIce(list, mid - 1, c, 1, size);
                    }
                    break;
            }

            return list;
        }

        private static void AddIce(List<IceCellSpec> list, int r, int c, int hp, int size)
        {
            if (r < 0 || r >= size || c < 0 || c >= size) return;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Row == r && list[i].Col == c) return;
            }
            list.Add(new IceCellSpec(r, c, Mathf.Clamp(hp, 1, 2)));
        }
    }
}
