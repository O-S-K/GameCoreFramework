using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace GameCore.Abstractions
{
    /// <summary>
    /// Ready-to-use base repository for read-only static master data (Items, Weapons, Upgrades, Levels).
    /// Supports populating from C# collections, ScriptableObject lists, or JSON (from Core.Assets / Core.Web / TextAsset).
    /// </summary>
    public class ConfigRepository<TId, TConfig> : IConfigRepository<TId, TConfig>
        where TConfig : IConfigRecord<TId>
    {
        private readonly Dictionary<TId, TConfig> _records;

        public int Count => _records.Count;

        public ConfigRepository(int initialCapacity = 16, IEqualityComparer<TId> comparer = null)
        {
            _records = new Dictionary<TId, TConfig>(initialCapacity, comparer);
        }

        public ConfigRepository(IEnumerable<TConfig> records, IEqualityComparer<TId> comparer = null)
            : this(16, comparer)
        {
            if (records != null)
                AddRange(records);
        }

        public void Add(TConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            _records[config.Id] = config;
        }

        public void AddRange(IEnumerable<TConfig> records)
        {
            if (records == null) return;
            foreach (var item in records)
            {
                if (item != null)
                    _records[item.Id] = item;
            }
        }

        public void ReplaceAll(IEnumerable<TConfig> records)
        {
            _records.Clear();
            AddRange(records);
        }

        /// <summary>
        /// Replaces repository contents from a JSON array string (e.g. loaded via Core.Assets or Core.Web).
        /// </summary>
        public int LoadFromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return 0;

            var list = JsonConvert.DeserializeObject<List<TConfig>>(json);
            ReplaceAll(list);
            return _records.Count;
        }

        public bool Contains(TId id) => _records.ContainsKey(id);

        public bool TryGet(TId id, out TConfig config) => _records.TryGetValue(id, out config);

        public TConfig GetOrThrow(TId id)
        {
            if (_records.TryGetValue(id, out var config))
                return config;

            throw new KeyNotFoundException($"[{GetType().Name}] Config record '{id}' not found.");
        }

        public IReadOnlyCollection<TConfig> GetAll() => _records.Values;
    }
}
