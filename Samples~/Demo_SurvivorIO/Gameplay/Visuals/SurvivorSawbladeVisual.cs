using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorSawbladeVisual : MonoBehaviour, IPoolable
    {
        public void OnSpawned() { }
        public void OnDespawned() { }
    }
}
