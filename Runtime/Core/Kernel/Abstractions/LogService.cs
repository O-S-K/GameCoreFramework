using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameCore.Kernel
{
    public enum LogLevel : byte
    {
        Trace = 0,
        Info = 1,
        Warning = 2,
        Error = 3,
        None = 4
    }

    public interface ILogSink
    {
        void Write(LogLevel level, string category, string message);
    }

    public interface ILogService
    {
        LogLevel MinLevel { get; set; }
        void AddSink(ILogSink sink);
        void RemoveSink(ILogSink sink);
        void Log(LogLevel level, string category, string message);
        void Trace(string message, string category = null);
        void Info(string message, string category = null);
        void Warn(string message, string category = null);
        void Error(string message, string category = null);
    }

    public sealed class UnityConsoleLogSink : ILogSink
    {
#if UNITY_EDITOR || GAMECORE_DEBUG || DEVELOPMENT_BUILD
        private static readonly string[] s_AutoPalette =
        {
            "#56B6C2", // Cyan
            "#98C379", // Green
            "#C678DD", // Purple
            "#E5C07B", // Gold
            "#61AFEF", // Blue
            "#E06C75"  // Coral
        };

        private static string GetCategoryHexColor(string category)
        {
            switch (category)
            {
                case "UI": return "#C678DD";
                case "Audio": return "#61AFEF";
                case "Pooling": return "#98C379";
                case "Storage": return "#56B6C2";
                case "Assets": return "#E5C07B";
                case "Web": return "#D19A66";
                case "Scene": return "#4EC9B0";
                case "Boot": return "#89DDFF";
                case "Performance": return "#7FD8BE";
                case "Data": return "#F2C57C";
                case "Security": return "#E06C75";
                default:
                    int hash = category.GetHashCode() & 0x7FFFFFFF;
                    return s_AutoPalette[hash % s_AutoPalette.Length];
            }
        }
#endif

        [HideInCallstack]
        public void Write(LogLevel level, string category, string message)
        {
            string formatted;
            if (string.IsNullOrEmpty(category))
            {
                formatted = message;
            }
            else
            {
#if UNITY_EDITOR || GAMECORE_DEBUG || DEVELOPMENT_BUILD
                formatted = $"<b><color={GetCategoryHexColor(category)}>[{category}]</color></b> {message}";
#else
                formatted = $"[{category}] {message}";
#endif
            }

            switch (level)
            {
                case LogLevel.Trace:
                case LogLevel.Info:
                    Debug.Log(formatted);
                    break;
                case LogLevel.Warning:
                    Debug.LogWarning(formatted);
                    break;
                case LogLevel.Error:
                    Debug.LogError(formatted);
                    break;
            }
        }
    }

    public sealed class LogService : ILogService
    {
        private readonly List<ILogSink> _sinks = new(4);

        /// <summary>Optional external category filter hook (used by com.gamecore.debug Editor Log Channel Filter). Return false to mute a category.</summary>
        public static Func<string, bool> GlobalCategoryFilter;
        /// <summary>Optional external minimum log level override (e.g. from Editor Log Channel Filter).</summary>
        public static LogLevel? GlobalMinLevelOverride;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        public LogLevel MinLevel { get; set; } = LogLevel.Info;
#else
        // Release builds default to Warning+ to avoid Debug.Log string/GC overhead on mobile
        public LogLevel MinLevel { get; set; } = LogLevel.Warning;
#endif

        public LogService(ILogSink defaultSink = null)
        {
            _sinks.Add(defaultSink ?? new UnityConsoleLogSink());
        }

        public void AddSink(ILogSink sink)
        {
            if (sink != null && !_sinks.Contains(sink))
                _sinks.Add(sink);
        }

        public void RemoveSink(ILogSink sink) => _sinks.Remove(sink);

        [HideInCallstack]
        public void Log(LogLevel level, string category, string message)
        {
            LogLevel effectiveMin = GlobalMinLevelOverride ?? MinLevel;
            if (level < effectiveMin || effectiveMin == LogLevel.None) return;
            if (GlobalCategoryFilter != null && !string.IsNullOrEmpty(category) && !GlobalCategoryFilter(category))
                return;

            for (int i = 0; i < _sinks.Count; i++)
                _sinks[i].Write(level, category, message);
        }

        [HideInCallstack]
        public void Trace(string message, string category = null) => Log(LogLevel.Trace, category, message);
        [HideInCallstack]
        public void Info(string message, string category = null) => Log(LogLevel.Info, category, message);
        [HideInCallstack]
        public void Warn(string message, string category = null) => Log(LogLevel.Warning, category, message);
        [HideInCallstack]
        public void Error(string message, string category = null) => Log(LogLevel.Error, category, message);
    }
}
