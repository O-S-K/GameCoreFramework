using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Pooling
{
    /// <summary>
    /// High-performance base class for pooled gameplay visuals (0 Update() methods):
    /// - Implements <see cref="IPoolable"/> and <see cref="ISwapBackItem"/> (O(1) SwapBackList tracking)
    /// - Caches Transform, Position, Rotation, and Active state to eliminate C++ Transform/GameObject interop in hot loops
    /// - Provides zero-alloc GPU-Instancing-friendly <see cref="SetTint"/> with color dirty-checking
    /// </summary>
    public abstract class PooledEntityBase : MonoBehaviour, IPoolable, ISwapBackItem
    {
        public int SwapIndex { get; set; } = -1;
        public Vector3 CachedPos;
        public Quaternion CachedRot = Quaternion.identity;
        public Transform CachedTransform { get; private set; }
        public bool IsActiveInSim { get; protected set; }

        private Renderer _cachedRenderer;
        private MaterialPropertyBlock _mpb;
        private Color _lastTint;
        private bool _hasLastTint;

        private static readonly int s_ColorId = Shader.PropertyToID("_Color");
        private static readonly int s_BaseColorId = Shader.PropertyToID("_BaseColor");

        protected virtual void Awake()
        {
            CachedTransform = transform;
        }

        public void SetPositionFast(Vector3 pos)
        {
            if (CachedTransform == null) CachedTransform = transform;
            CachedPos = pos;
            CachedTransform.position = pos;
        }

        public void SetPoseFast(Vector3 pos, Quaternion rot)
        {
            if (CachedTransform == null) CachedTransform = transform;
            CachedPos = pos;
            CachedRot = rot;
            CachedTransform.SetPositionAndRotation(pos, rot);
        }

        public void SetScaleFast(Vector3 scale)
        {
            if (CachedTransform == null) CachedTransform = transform;
            CachedTransform.localScale = scale;
        }

        /// <summary>
        /// Applies a per-instance tint via cached MaterialPropertyBlock (0 GC, skips redundant SetPropertyBlock calls).
        /// Works with GPU Instancing when the shader declares _Color/_BaseColor as an instanced property
        /// (e.g. the package samples "Shader - Instanced Lit" for the Built-in RP or "Shader - Instanced Lit (URP)").
        /// </summary>
        public void SetTint(Color color)
        {
            if (_hasLastTint && _lastTint == color) return;
            if (_cachedRenderer == null) _cachedRenderer = GetComponentInChildren<Renderer>();
            if (_cachedRenderer == null) return;

            _hasLastTint = true;
            _lastTint = color;
            _mpb ??= new MaterialPropertyBlock();
            _mpb.SetColor(s_ColorId, color);
            _mpb.SetColor(s_BaseColorId, color);
            _cachedRenderer.SetPropertyBlock(_mpb);
        }

        public void ResetTintCache()
        {
            _hasLastTint = false;
        }

        public virtual void OnSpawned()
        {
            if (CachedTransform == null) CachedTransform = transform;
            CachedPos = CachedTransform.position;
            CachedRot = CachedTransform.rotation;
            IsActiveInSim = true;
        }

        public virtual void OnDespawned()
        {
            IsActiveInSim = false;
            // Intentionally do NOT reset SwapIndex here so PoolLimitMode.RecycleOldest never duplicates in SwapBackList!
        }
    }
}
