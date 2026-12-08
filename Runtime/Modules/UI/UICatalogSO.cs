using System;
using System.Collections.Generic;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.UI
{
    public interface IUIViewCatalog
    {
        bool TryResolveEntry(Type viewType, out UIViewCatalogEntry entry);
        string GetKey(Type viewType);
    }

    [Serializable]
    public sealed class UIViewCatalogEntry
    {
        public string ViewTypeName;
        public string AssetKey;
        public GameObject Prefab;
        public bool PreloadOnInit;
    }

    /// <summary>
    /// Inspector-friendly UI catalog mapping View types to direct Prefabs or Addressables keys.
    /// </summary>
    [CreateAssetMenu(fileName = "UICatalogSO", menuName = "GameCore/UI/UI Catalog")]
    public sealed class UICatalogSO : ScriptableObject, IUIViewCatalog
    {
        public List<UIViewCatalogEntry> Entries = new();
        private Dictionary<string, UIViewCatalogEntry> _lookup;

        public bool TryResolveEntry(Type viewType, out UIViewCatalogEntry entry)
        {
            BuildLookupIfNeeded();
            if (_lookup.TryGetValue(viewType.Name, out entry)) return true;
            if (!string.IsNullOrEmpty(viewType.FullName) && _lookup.TryGetValue(viewType.FullName, out entry)) return true;
            entry = null;
            return false;
        }

        public string GetKey(Type viewType)
        {
            if (TryResolveEntry(viewType, out var entry) && !string.IsNullOrEmpty(entry.AssetKey))
                return entry.AssetKey;
            return viewType.Name;
        }

        private void BuildLookupIfNeeded()
        {
            if (_lookup != null) return;
            _lookup = new Dictionary<string, UIViewCatalogEntry>(Entries.Count);
            for (int i = 0; i < Entries.Count; i++)
            {
                var e = Entries[i];
                if (e == null) continue;
                if (!string.IsNullOrEmpty(e.ViewTypeName))
                    _lookup[e.ViewTypeName] = e;
                else if (e.Prefab != null)
                {
                    var view = e.Prefab.GetComponent<UIViewBase>();
                    if (view != null)
                        _lookup[view.GetType().Name] = e;
                }
            }
        }

        private void OnValidate()
        {
            _lookup = null;
            if (Entries == null) return;
            for (int i = 0; i < Entries.Count; i++)
            {
                var e = Entries[i];
                if (e == null || e.Prefab == null) continue;
                var view = e.Prefab.GetComponent<UIViewBase>();
                if (view != null)
                {
                    string typeName = view.GetType().Name;
                    e.ViewTypeName = typeName;
                    if (string.IsNullOrEmpty(e.AssetKey))
                        e.AssetKey = typeName;
                }
            }
        }
    }

    public sealed class DictionaryUIViewCatalog : IUIViewCatalog
    {
        private readonly Dictionary<Type, UIViewCatalogEntry> _map = new(32);

        public DictionaryUIViewCatalog Map<TView>(string assetKey, bool preload = false) where TView : Component, IUIView
        {
            _map[typeof(TView)] = new UIViewCatalogEntry
            {
                ViewTypeName = typeof(TView).Name,
                AssetKey = assetKey,
                PreloadOnInit = preload
            };
            return this;
        }

        public DictionaryUIViewCatalog MapPrefab<TView>(TView prefab) where TView : Component, IUIView
        {
            _map[typeof(TView)] = new UIViewCatalogEntry
            {
                ViewTypeName = typeof(TView).Name,
                Prefab = prefab != null ? prefab.gameObject : null
            };
            return this;
        }

        public bool TryResolveEntry(Type viewType, out UIViewCatalogEntry entry) => _map.TryGetValue(viewType, out entry);

        public string GetKey(Type viewType) =>
            _map.TryGetValue(viewType, out var entry) && !string.IsNullOrEmpty(entry.AssetKey)
                ? entry.AssetKey
                : viewType.Name;
    }
}
