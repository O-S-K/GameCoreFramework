using System;
using System.Collections;
using System.Collections.Generic;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Data
{
    /// <summary>
    /// Non-generic ScriptableObject base for all baked data tables so Editor tools,
    /// Dashboard tabs, and DataCatalogSO can discover and bake tables generically.
    /// </summary>
    public abstract class DataTableBaseSO : ScriptableObject
    {
        [Header("Data Source (CSV / Google Sheets)")]
        [Tooltip("Relative path inside project, e.g. Assets/Data/Tables/Enemies.csv")]
        public string SourceCsvPath = string.Empty;
        [Tooltip("Optional Google Sheets CSV export URL: https://docs.google.com/spreadsheets/d/{ID}/export?format=csv&gid={GID}")]
        public string GoogleSheetCsvUrl = string.Empty;

        [Header("Bake Metadata (Auto-Generated)")]
        [SerializeField] private string _lastBakedUtc = string.Empty;
        [SerializeField] private string _contentHash = string.Empty;

        public string LastBakedUtc => _lastBakedUtc;
        public string ContentHash => _contentHash;
        public abstract Type RowType { get; }
        public abstract Type KeyType { get; }
        public abstract int TotalRowCount { get; }

        public abstract void ApplyBakedRows(IList rows, string contentHash, string bakedUtc);

        protected void SetBakeMetadata(string contentHash, string bakedUtc)
        {
            _contentHash = contentHash ?? string.Empty;
            _lastBakedUtc = bakedUtc ?? string.Empty;
        }
    }

    /// <summary>
    /// Zero-GC O(1) indexed typed ScriptableObject table baked from CSV / Google Sheets.
    /// Supports A/B testing variant overrides transparently: queries check ActiveVariant first,
    /// then fall back to the base row.
    /// </summary>
    public abstract class DataTableSO<TKey, TRow> : DataTableBaseSO where TRow : IDataRow<TKey>
    {
        [SerializeField] private List<TRow> _rows = new List<TRow>();

        private Dictionary<TKey, TRow> _baseIndex;
        private Dictionary<string, Dictionary<TKey, TRow>> _variantIndices;
        private List<TRow> _baseRowsCache;
        private bool _indexed;

        public override Type RowType => typeof(TRow);
        public override Type KeyType => typeof(TKey);
        public override int TotalRowCount => _rows != null ? _rows.Count : 0;

        public IReadOnlyList<TRow> RawRows => _rows;

        public IReadOnlyList<TRow> AllBaseRows
        {
            get
            {
                EnsureIndexed();
                return _baseRowsCache;
            }
        }

        public bool TryGet(TKey id, out TRow row, string abVariant = null)
        {
            EnsureIndexed();

            if (!string.IsNullOrEmpty(abVariant) &&
                _variantIndices != null &&
                _variantIndices.TryGetValue(abVariant, out var variantMap) &&
                variantMap.TryGetValue(id, out row))
            {
                return true;
            }

            return _baseIndex.TryGetValue(id, out row);
        }

        public TRow GetRequired(TKey id, string abVariant = null)
        {
            if (TryGet(id, out var row, abVariant))
                return row;
            throw new KeyNotFoundException($"[{name}] Data row with key '{id}' (variant='{abVariant ?? "base"}') not found.");
        }

        public bool Contains(TKey id, string abVariant = null)
        {
            return TryGet(id, out _, abVariant);
        }

        /// <summary>
        /// Zero-GC filtered query into a caller-owned list buffer, respecting A/B variant overrides.
        /// </summary>
        public int FillWhere(Predicate<TRow> predicate, List<TRow> results, string abVariant = null)
        {
            if (predicate == null || results == null) return 0;
            EnsureIndexed();

            int added = 0;
            Dictionary<TKey, TRow> variantMap = null;
            if (!string.IsNullOrEmpty(abVariant) && _variantIndices != null)
                _variantIndices.TryGetValue(abVariant, out variantMap);

            for (int i = 0; i < _baseRowsCache.Count; i++)
            {
                TRow candidate = _baseRowsCache[i];
                if (variantMap != null && variantMap.TryGetValue(candidate.Id, out TRow overridden))
                    candidate = overridden;

                if (predicate(candidate))
                {
                    results.Add(candidate);
                    added++;
                }
            }

            return added;
        }

        public void RebuildIndex()
        {
            _indexed = false;
            EnsureIndexed();
        }

        public override void ApplyBakedRows(IList rows, string contentHash, string bakedUtc)
        {
            _rows = new List<TRow>(rows != null ? rows.Count : 0);
            if (rows != null)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i] is TRow typed)
                        _rows.Add(typed);
                }
            }

            SetBakeMetadata(contentHash, bakedUtc);
            RebuildIndex();
        }

        private void OnEnable()
        {
            _indexed = false;
        }

        private void EnsureIndexed()
        {
            if (_indexed) return;

            int count = _rows != null ? _rows.Count : 0;
            _baseIndex = new Dictionary<TKey, TRow>(count);
            _baseRowsCache = new List<TRow>(count);
            _variantIndices = null;

            for (int i = 0; i < count; i++)
            {
                TRow row = _rows[i];
                if (row == null) continue;

                string variant = row.Variant;
                if (string.IsNullOrEmpty(variant))
                {
                    _baseIndex[row.Id] = row;
                    _baseRowsCache.Add(row);
                }
                else
                {
                    if (_variantIndices == null)
                        _variantIndices = new Dictionary<string, Dictionary<TKey, TRow>>(StringComparer.OrdinalIgnoreCase);

                    if (!_variantIndices.TryGetValue(variant, out var map))
                    {
                        map = new Dictionary<TKey, TRow>();
                        _variantIndices[variant] = map;
                    }
                    map[row.Id] = row;
                }
            }

            _indexed = true;
        }
    }
}
