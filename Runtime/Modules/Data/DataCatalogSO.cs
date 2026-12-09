using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Data
{
    /// <summary>
    /// Registry ScriptableObject holding all baked DataTableBaseSO assets loaded into Core.Data at boot.
    /// Must live in its own file matching its class name so Unity serializes asset references cleanly.
    /// </summary>
    [CreateAssetMenu(fileName = "DataCatalogSO", menuName = "GameCore/Data/Data Catalog")]
    public sealed class DataCatalogSO : ScriptableObject
    {
        [Tooltip("Baked DataTableSO assets registered into Core.Data at boot.")]
        public List<DataTableBaseSO> Tables = new List<DataTableBaseSO>();
    }
}
