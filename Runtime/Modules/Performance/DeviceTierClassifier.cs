using System;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Performance
{
    public readonly struct DeviceHardwareSpecs
    {
        public readonly int SystemMemoryMB;
        public readonly int GraphicsMemoryMB;
        public readonly int ProcessorCount;
        public readonly string GraphicsDeviceName;
        public readonly bool IsMobilePlatform;

        public DeviceHardwareSpecs(
            int systemMemoryMB,
            int graphicsMemoryMB,
            int processorCount,
            string graphicsDeviceName,
            bool isMobilePlatform)
        {
            SystemMemoryMB = systemMemoryMB;
            GraphicsMemoryMB = graphicsMemoryMB;
            ProcessorCount = processorCount;
            GraphicsDeviceName = graphicsDeviceName ?? string.Empty;
            IsMobilePlatform = isMobilePlatform;
        }

        public static DeviceHardwareSpecs CaptureCurrentDevice()
        {
            return new DeviceHardwareSpecs(
                SystemInfo.systemMemorySize,
                SystemInfo.graphicsMemorySize,
                SystemInfo.processorCount,
                SystemInfo.graphicsDeviceName,
                Application.isMobilePlatform);
        }
    }

    /// <summary>
    /// Deterministic, zero-allocation mobile &amp; desktop device tier classifier.
    /// Evaluates RAM, VRAM, CPU cores, and known GPU families into Low / Medium / High / Ultra.
    /// </summary>
    public static class DeviceTierClassifier
    {
        public static DeviceTier Classify(in DeviceHardwareSpecs specs)
        {
            string gpu = specs.GraphicsDeviceName;

            // Explicit low-end mobile GPUs
            if (ContainsIgnoreCase(gpu, "PowerVR GE8") ||
                ContainsIgnoreCase(gpu, "Mali-G52") ||
                ContainsIgnoreCase(gpu, "Mali-G57") ||
                ContainsIgnoreCase(gpu, "Mali-T") ||
                ContainsIgnoreCase(gpu, "Adreno (TM) 5") ||
                ContainsIgnoreCase(gpu, "Adreno 5") ||
                ContainsIgnoreCase(gpu, "Adreno (TM) 610") ||
                ContainsIgnoreCase(gpu, "Adreno 610"))
            {
                return specs.SystemMemoryMB >= 6000 ? DeviceTier.Medium : DeviceTier.Low;
            }

            // Explicit flagship mobile GPUs
            if (ContainsIgnoreCase(gpu, "Adreno (TM) 74") ||
                ContainsIgnoreCase(gpu, "Adreno (TM) 75") ||
                ContainsIgnoreCase(gpu, "Adreno (TM) 8") ||
                ContainsIgnoreCase(gpu, "Adreno 74") ||
                ContainsIgnoreCase(gpu, "Adreno 75") ||
                ContainsIgnoreCase(gpu, "Adreno 8") ||
                ContainsIgnoreCase(gpu, "Apple A16") ||
                ContainsIgnoreCase(gpu, "Apple A17") ||
                ContainsIgnoreCase(gpu, "Apple A18") ||
                ContainsIgnoreCase(gpu, "Apple M"))
            {
                return specs.SystemMemoryMB >= 6000 ? DeviceTier.Ultra : DeviceTier.High;
            }

            if (specs.IsMobilePlatform)
            {
                if (specs.SystemMemoryMB <= 3200 || specs.ProcessorCount <= 4)
                    return DeviceTier.Low;
                if (specs.SystemMemoryMB <= 5200)
                    return DeviceTier.Medium;
                if (specs.SystemMemoryMB <= 7800)
                    return DeviceTier.High;
                return DeviceTier.Ultra;
            }

            // Desktop / Editor heuristics
            if (specs.SystemMemoryMB <= 4096 || specs.GraphicsMemoryMB <= 1024)
                return DeviceTier.Low;
            if (specs.SystemMemoryMB <= 8192 || specs.GraphicsMemoryMB <= 2048)
                return DeviceTier.Medium;
            if (specs.SystemMemoryMB <= 16384 || specs.GraphicsMemoryMB <= 6144)
                return DeviceTier.High;
            return DeviceTier.Ultra;
        }

        private static bool ContainsIgnoreCase(string source, string value)
        {
            return !string.IsNullOrEmpty(source) &&
                   source.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
