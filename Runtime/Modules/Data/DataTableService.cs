using System;
using System.Collections.Generic;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Data
{
    [CreateAssetMenu(fileName = "DataCatalogSO", menuName = "GameCore/Data/Data Catalog")]
    public sealed class DataCatalogSO : ScriptableObject
    {
        [Tooltip("Baked DataTableSO assets registered into Core.Data at boot.")]
        public List<DataTableBaseSO> Tables = new List<DataTableBaseSO>();
    }

    public sealed class DataTableService : IDataTableService
    {
        private readonly Dictionary<Type, DataTableBaseSO> _tablesByType = new Dictionary<Type, DataTableBaseSO>(16);

        public string ActiveVariant { get; private set; } = string.Empty;

        public DataTableService(DataCatalogSO catalog = null)
        {
            if (catalog?.Tables != null)
            {
                for (int i = 0; i < catalog.Tables.Count; i++)
                    Register(catalog.Tables[i]);
            }
        }

        public void Register(DataTableBaseSO table)
        {
            if (table == null) return;
            _tablesByType[table.GetType()] = table;
        }

        public void SetActiveVariant(string variant)
        {
            ActiveVariant = variant ?? string.Empty;
        }

        public TTable GetTable<TTable>() where TTable : class
        {
            if (TryGetTable<TTable>(out var table))
                return table;
            throw new KeyNotFoundException($"[GameCore.Data] Data table '{typeof(TTable).Name}' is not registered in DataCatalogSO.");
        }

        public bool TryGetTable<TTable>(out TTable table) where TTable : class
        {
            if (_tablesByType.TryGetValue(typeof(TTable), out var found) && found is TTable typed)
            {
                table = typed;
                return true;
            }
            table = null;
            return false;
        }

        public bool TryGetRow<TTable, TKey, TRow>(TKey id, out TRow row)
            where TTable : DataTableSO<TKey, TRow>
            where TRow : IDataRow<TKey>
        {
            if (TryGetTable<TTable>(out var table))
                return table.TryGet(id, out row, ActiveVariant);
            row = default;
            return false;
        }
    }

    public sealed class DataModuleInstaller : IModuleInstaller
    {
        private readonly DataCatalogSO _catalog;

        public DataModuleInstaller(DataCatalogSO catalog = null)
        {
            _catalog = catalog;
        }

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<IDataTableService>(_ => new DataTableService(_catalog));
        }
    }
}
