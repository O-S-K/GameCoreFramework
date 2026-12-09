using System;
using System.Collections.Generic;

namespace GameCore.Abstractions
{
    /// <summary>
    /// Marks a row class/struct stored inside a baked DataTableSO.
    /// Optional Variant enables A/B testing overrides on the same primary key (null/empty = base row).
    /// </summary>
    public interface IDataRow<out TKey>
    {
        TKey Id { get; }
        string Variant { get; }
    }

    /// <summary>
    /// Optional hook implemented by row types to enforce designer balance invariants during bake
    /// (e.g. Hp &gt; 0, DropWeight &gt;= 0, UnlockLevel &gt;= 1).
    /// </summary>
    public interface IDataRowValidatable
    {
        void ValidateRow(List<string> errors);
    }

    /// <summary>
    /// Maps a serialized C# field to a CSV / Google Sheets column header.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field, AllowMultiple = false)]
    public sealed class DataColumnAttribute : Attribute
    {
        public string ColumnName { get; }
        public bool Required { get; set; } = true;
        public string DefaultValue { get; set; }

        public DataColumnAttribute(string columnName)
        {
            ColumnName = columnName;
        }
    }

    /// <summary>
    /// Typed runtime data table query service with A/B variant overlay support.
    /// </summary>
    public interface IDataTableService
    {
        string ActiveVariant { get; }
        void SetActiveVariant(string variant);
        TTable GetTable<TTable>() where TTable : class;
        bool TryGetTable<TTable>(out TTable table) where TTable : class;
    }
}
