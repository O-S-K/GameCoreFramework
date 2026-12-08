using System;
using System.Collections.Generic;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Pooling
{
    [Serializable]
    public sealed class PoolCatalogEntry
    {
        public string Group = "Default";
        public string AssetKey;
        public GameObject Prefab;
        public int PrewarmCount = 5;
        public int MaxSize = 0;
        public PoolLimitMode LimitMode = PoolLimitMode.Expand;
        public int SpreadItemsPerFrame = 0;
        public bool SceneBound = false;
    }

    /// <summary>
    /// ScriptableObject catalog for configuring prewarm pools directly in the Unity Inspector.
    /// Automatically fills AssetKey from Prefab.name when left blank so you can call Core.Pool.Spawn("PrefabName", pos) synchronously!
    /// </summary>
    [CreateAssetMenu(fileName = "PoolCatalogSO", menuName = "GameCore/Pooling/Pool Catalog")]
    public sealed class PoolCatalogSO : ScriptableObject
    {
        public List<PoolCatalogEntry> Entries = new();

        private void OnValidate()
        {
            if (Entries == null) return;
            for (int i = 0; i < Entries.Count; i++)
            {
                var e = Entries[i];
                if (e != null && e.Prefab != null && string.IsNullOrEmpty(e.AssetKey))
                    e.AssetKey = e.Prefab.name;
            }
        }
    }
}
