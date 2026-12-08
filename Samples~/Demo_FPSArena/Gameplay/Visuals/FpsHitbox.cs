using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    // ===========================
    // LIGHTWEIGHT SCENE COMPONENTS (0 Update() calls!)
    // ===========================
    public sealed class FpsHitbox : MonoBehaviour
    {
        public bool IsHead;
        public FpsBotVisual OwnerBot;
    }
}
