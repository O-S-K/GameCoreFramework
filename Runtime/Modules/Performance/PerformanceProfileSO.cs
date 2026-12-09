using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Performance
{
    /// <summary>
    /// Configurable per-tier mobile performance profile (Low / Medium / High / Ultra)
    /// plus adaptive FPS/thermal guard thresholds and Editor tier override.
    /// </summary>
    [CreateAssetMenu(fileName = "PerformanceProfileSO", menuName = "GameCore/Performance Profile")]
    public sealed class PerformanceProfileSO : ScriptableObject
    {
        [Header("Tier Presets")]
        public PerformanceTierPreset Low = PerformanceTierPreset.CreateDefault(DeviceTier.Low);
        public PerformanceTierPreset Medium = PerformanceTierPreset.CreateDefault(DeviceTier.Medium);
        public PerformanceTierPreset High = PerformanceTierPreset.CreateDefault(DeviceTier.High);
        public PerformanceTierPreset Ultra = PerformanceTierPreset.CreateDefault(DeviceTier.Ultra);

        [Header("Adaptive Thermal / FPS Guard")]
        public bool EnableAdaptiveGuard = true;
        [Tooltip("Sample window duration (seconds) before evaluating step-down.")]
        [Min(1f)] public float SampleWindowSeconds = 4f;
        [Tooltip("Fraction of TargetFrameRate below which sustained FPS triggers a step-down (e.g. 0.72 => <43 FPS on 60 FPS target).")]
        [Range(0.4f, 0.9f)] public float StepDownFpsRatio = 0.72f;
        [Tooltip("Consecutive bad windows before stepping down one tier.")]
        [Min(1)] public int ConsecutiveWindowsToStepDown = 2;
        [Tooltip("Minimum battery level (0..1) to automatically activate Battery Saver on mobile (0 = disabled).")]
        [Range(0f, 0.4f)] public float AutoBatterySaverThreshold = 0.15f;

        [Header("Editor Simulation")]
        public bool OverrideTierInEditor = false;
        public DeviceTier EditorSimulatedTier = DeviceTier.High;

        public PerformanceTierPreset GetPreset(DeviceTier tier)
        {
            switch (tier)
            {
                case DeviceTier.Low: return Low;
                case DeviceTier.Medium: return Medium;
                case DeviceTier.High: return High;
                default: return Ultra;
            }
        }
    }
}
