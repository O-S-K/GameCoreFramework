using System;
using System.Reflection;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;
using UnityEngine.Rendering;

namespace GameCore.Performance
{
    /// <summary>
    /// Zero-GC runtime performance, device tier, dynamic resolution, and adaptive thermal/FPS guard service.
    /// Registered as IUnscaledTickable in TickGroup.System (zero MonoBehaviour.Update()).
    /// </summary>
    public sealed class PerformanceService : IPerformanceService, IUnscaledTickable, ITickGrouped, IDisposable
    {
        private const string SavedTierPrefsKey = "GameCore.Performance.SavedTier";

        private readonly PerformanceProfileSO _profile;
        private readonly IEventBus _eventBus;
        private readonly ILogService _log;
        private readonly ITickService _tick;
        private readonly bool _applyUnitySettings;

        // Cached reflection for optional URP UniversalRenderPipelineAsset.renderScale (0 external package dep)
        private static PropertyInfo s_UrpRenderScaleProp;
        private static Type s_UrpAssetTypeCached;

        private float _windowAccumTime;
        private int _windowFrameCount;
        private int _consecutiveLowFpsWindows;
        private bool _disposed;

        public TickGroup TickGroup => TickGroup.Default;
        public DeviceTier DetectedTier { get; }
        public DeviceTier ActiveTier { get; private set; }
        public int TargetFrameRate { get; private set; } = 60;
        public float RenderScale { get; private set; } = 1f;
        public bool AdaptiveGuardEnabled { get; private set; }
        public bool BatterySaverActive { get; private set; }
        public float SmoothedFps { get; private set; } = 60f;

        public PerformanceService(
            PerformanceProfileSO profile = null,
            IEventBus eventBus = null,
            ILogService log = null,
            ITickService tick = null,
            DeviceHardwareSpecs? specsOverride = null,
            bool applyUnitySettings = true)
        {
            _profile = profile;
            _eventBus = eventBus;
            _log = log;
            _tick = tick;
            _applyUnitySettings = applyUnitySettings;

            var specs = specsOverride ?? DeviceHardwareSpecs.CaptureCurrentDevice();
            DetectedTier = DeviceTierClassifier.Classify(in specs);

            DeviceTier initialTier = DetectedTier;
#if UNITY_EDITOR
            if (_profile != null && _profile.OverrideTierInEditor)
                initialTier = _profile.EditorSimulatedTier;
#endif
            if (_applyUnitySettings && PlayerPrefs.HasKey(SavedTierPrefsKey))
            {
                int saved = PlayerPrefs.GetInt(SavedTierPrefsKey, (int)initialTier);
                if (saved >= (int)DeviceTier.Low && saved <= (int)DeviceTier.Ultra)
                    initialTier = (DeviceTier)saved;
            }

            AdaptiveGuardEnabled = _profile == null || _profile.EnableAdaptiveGuard;
            ApplyTierInternal(initialTier, triggeredByGuard: false, publishEvent: false);
            _tick?.Register(this);
        }

        public void SetTier(DeviceTier tier, bool persist = false)
        {
            if (persist && _applyUnitySettings)
            {
                PlayerPrefs.SetInt(SavedTierPrefsKey, (int)tier);
                PlayerPrefs.Save();
            }
            _consecutiveLowFpsWindows = 0;
            ApplyTierInternal(tier, triggeredByGuard: false, publishEvent: true);
        }

        public void ResetToDetectedTier()
        {
            if (_applyUnitySettings && PlayerPrefs.HasKey(SavedTierPrefsKey))
            {
                PlayerPrefs.DeleteKey(SavedTierPrefsKey);
                PlayerPrefs.Save();
            }
            _consecutiveLowFpsWindows = 0;
            ApplyTierInternal(DetectedTier, triggeredByGuard: false, publishEvent: true);
        }

        public void SetTargetFrameRate(int fps)
        {
            TargetFrameRate = Mathf.Clamp(fps, 15, 240);
            if (_applyUnitySettings)
                Application.targetFrameRate = TargetFrameRate;
        }

        public void SetRenderScale(float scale)
        {
            RenderScale = Mathf.Clamp(scale, 0.5f, 1.5f);
            if (_applyUnitySettings)
                ApplyRenderScale(RenderScale);
        }

        public void SetAdaptiveGuardEnabled(bool enabled)
        {
            AdaptiveGuardEnabled = enabled;
            _consecutiveLowFpsWindows = 0;
            _windowAccumTime = 0f;
            _windowFrameCount = 0;
        }

        public void SetBatterySaver(bool enabled)
        {
            if (BatterySaverActive == enabled) return;
            BatterySaverActive = enabled;
            if (enabled)
            {
                SetTargetFrameRate(Mathf.Min(TargetFrameRate, 30));
                SetRenderScale(Mathf.Min(RenderScale, 0.8f));
            }
            else
            {
                ApplyTierInternal(ActiveTier, triggeredByGuard: false, publishEvent: false);
            }
        }

        public void UnscaledTick(float unscaledDeltaTime)
        {
            if (_disposed || unscaledDeltaTime <= 0f || unscaledDeltaTime > 0.5f)
                return;

            _windowAccumTime += unscaledDeltaTime;
            _windowFrameCount++;

            float windowDuration = _profile != null ? Mathf.Max(1f, _profile.SampleWindowSeconds) : 4f;
            if (_windowAccumTime < windowDuration)
                return;

            SmoothedFps = _windowFrameCount / _windowAccumTime;
            _windowAccumTime = 0f;
            _windowFrameCount = 0;

            if (!AdaptiveGuardEnabled)
                return;

            // Optional mobile battery saver check (0-GC)
            float batteryThreshold = _profile != null ? _profile.AutoBatterySaverThreshold : 0.15f;
            if (batteryThreshold > 0f && Application.isMobilePlatform && !BatterySaverActive)
            {
                float battery = SystemInfo.batteryLevel;
                if (battery > 0f && battery <= batteryThreshold && SystemInfo.batteryStatus == BatteryStatus.Discharging)
                {
                    _log?.Warn($"Low battery ({battery:P0}) detected. Enabling Battery Saver.", "Performance");
                    SetBatterySaver(true);
                    return;
                }
            }

            if (ActiveTier <= DeviceTier.Low)
                return;

            float ratio = _profile != null ? _profile.StepDownFpsRatio : 0.72f;
            int requiredWindows = _profile != null ? Mathf.Max(1, _profile.ConsecutiveWindowsToStepDown) : 2;
            float thresholdFps = Mathf.Min(TargetFrameRate, 60) * ratio;

            if (SmoothedFps < thresholdFps)
            {
                _consecutiveLowFpsWindows++;
                if (_consecutiveLowFpsWindows >= requiredWindows)
                {
                    _consecutiveLowFpsWindows = 0;
                    DeviceTier nextTier = (DeviceTier)((int)ActiveTier - 1);
                    _log?.Warn(
                        $"Adaptive Guard: sustained {SmoothedFps:0.0} FPS (< {thresholdFps:0.0}). Stepping down {ActiveTier} -> {nextTier}.",
                        "Performance");
                    ApplyTierInternal(nextTier, triggeredByGuard: true, publishEvent: true);
                }
            }
            else
            {
                _consecutiveLowFpsWindows = 0;
            }
        }

        private void ApplyTierInternal(DeviceTier tier, bool triggeredByGuard, bool publishEvent)
        {
            DeviceTier previous = ActiveTier;
            ActiveTier = tier;

            PerformanceTierPreset preset = _profile != null
                ? _profile.GetPreset(tier)
                : PerformanceTierPreset.CreateDefault(tier);

            TargetFrameRate = Mathf.Clamp(preset.TargetFrameRate, 15, 240);
            RenderScale = Mathf.Clamp(preset.RenderScale, 0.5f, 1.5f);

            if (_applyUnitySettings)
            {
                QualitySettings.vSyncCount = Mathf.Clamp(preset.VSyncCount, 0, 2);
                Application.targetFrameRate = TargetFrameRate;

                int maxQuality = QualitySettings.names != null ? QualitySettings.names.Length - 1 : 0;
                if (maxQuality >= 0 && preset.QualityLevelIndex >= 0)
                {
                    int clampedQuality = Mathf.Clamp(preset.QualityLevelIndex, 0, maxQuality);
                    if (QualitySettings.GetQualityLevel() != clampedQuality)
                        QualitySettings.SetQualityLevel(clampedQuality, applyExpensiveChanges: true);
                }

                if (preset.AntiAliasing == 0 || preset.AntiAliasing == 2 || preset.AntiAliasing == 4 || preset.AntiAliasing == 8)
                    QualitySettings.antiAliasing = preset.AntiAliasing;

                ApplyRenderScale(RenderScale);
            }

            if (publishEvent && previous != tier)
                _eventBus?.Publish(new PerformanceTierChangedEvent(previous, tier, triggeredByGuard));
        }

        private static void ApplyRenderScale(float scale)
        {
            // 1. Try URP RenderPipelineAsset.renderScale via cached reflection (zero hard URP dependency)
            var pipeline = GraphicsSettings.currentRenderPipeline;
            if (pipeline != null)
            {
                Type pipeType = pipeline.GetType();
                if (s_UrpAssetTypeCached != pipeType)
                {
                    s_UrpAssetTypeCached = pipeType;
                    s_UrpRenderScaleProp = pipeType.GetProperty("renderScale", BindingFlags.Public | BindingFlags.Instance);
                }

                if (s_UrpRenderScaleProp != null && s_UrpRenderScaleProp.CanWrite)
                {
                    try
                    {
                        s_UrpRenderScaleProp.SetValue(pipeline, scale);
                        return;
                    }
                    catch { }
                }
            }

            // 2. Built-in / fallback dynamic resolution
            try
            {
                ScalableBufferManager.ResizeBuffers(scale, scale);
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _tick?.Unregister(this);
        }
    }
}
