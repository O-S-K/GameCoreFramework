using System;
using GameCore.Kernel;

namespace GameCore.Abstractions
{
    public enum DeviceTier
    {
        Low = 0,
        Medium = 1,
        High = 2,
        Ultra = 3
    }

    [Serializable]
    public struct PerformanceTierPreset
    {
        public int TargetFrameRate;
        public int QualityLevelIndex;
        public float RenderScale;
        public int VSyncCount;
        public int AntiAliasing;

        public static PerformanceTierPreset CreateDefault(DeviceTier tier)
        {
            switch (tier)
            {
                case DeviceTier.Low:
                    return new PerformanceTierPreset
                    {
                        TargetFrameRate = 30,
                        QualityLevelIndex = 0,
                        RenderScale = 0.75f,
                        VSyncCount = 0,
                        AntiAliasing = 0
                    };
                case DeviceTier.Medium:
                    return new PerformanceTierPreset
                    {
                        TargetFrameRate = 60,
                        QualityLevelIndex = 1,
                        RenderScale = 0.85f,
                        VSyncCount = 0,
                        AntiAliasing = 0
                    };
                case DeviceTier.High:
                    return new PerformanceTierPreset
                    {
                        TargetFrameRate = 60,
                        QualityLevelIndex = 2,
                        RenderScale = 1.0f,
                        VSyncCount = 0,
                        AntiAliasing = 2
                    };
                default:
                    return new PerformanceTierPreset
                    {
                        TargetFrameRate = 120,
                        QualityLevelIndex = 3,
                        RenderScale = 1.0f,
                        VSyncCount = 0,
                        AntiAliasing = 4
                    };
            }
        }
    }

    public readonly struct PerformanceTierChangedEvent : IEvent
    {
        public readonly DeviceTier PreviousTier;
        public readonly DeviceTier NewTier;
        public readonly bool TriggeredByThermalGuard;

        public PerformanceTierChangedEvent(DeviceTier previousTier, DeviceTier newTier, bool triggeredByThermalGuard)
        {
            PreviousTier = previousTier;
            NewTier = newTier;
            TriggeredByThermalGuard = triggeredByThermalGuard;
        }
    }

    /// <summary>
    /// Runtime device tier, target frame rate, render scale / dynamic resolution,
    /// and adaptive thermal/FPS guard service.
    /// </summary>
    public interface IPerformanceService
    {
        DeviceTier DetectedTier { get; }
        DeviceTier ActiveTier { get; }
        int TargetFrameRate { get; }
        float RenderScale { get; }
        bool AdaptiveGuardEnabled { get; }
        bool BatterySaverActive { get; }
        float SmoothedFps { get; }

        void SetTier(DeviceTier tier, bool persist = false);
        void SetTargetFrameRate(int fps);
        void SetRenderScale(float scale);
        void SetAdaptiveGuardEnabled(bool enabled);
        void SetBatterySaver(bool enabled);
        void ResetToDetectedTier();
    }
}
