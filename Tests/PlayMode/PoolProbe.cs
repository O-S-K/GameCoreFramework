using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Tests.PlayMode
{
    /// <summary>Counts pool lifecycle callbacks so tests can assert IPoolable is honoured.</summary>
    public sealed class PoolProbe : MonoBehaviour, IPoolable
    {
        public int SpawnedCount { get; private set; }
        public int DespawnedCount { get; private set; }

        public void OnSpawned() => SpawnedCount++;
        public void OnDespawned() => DespawnedCount++;
    }
}
