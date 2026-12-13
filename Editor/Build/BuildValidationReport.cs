#if UNITY_EDITOR
using System.Collections.Generic;
using System.Text;

namespace GameCore.Editor.Build
{
    public enum BuildValidationSeverity
    {
        Pass = 0,
        Warning = 1,
        Error = 2
    }

    /// <summary>One pre-build check result.</summary>
    public sealed class BuildValidationItem
    {
        public BuildValidationSeverity Severity;
        /// <summary>Stable code for filtering and CI logs, e.g. FORBIDDEN_DEFINE.</summary>
        public string Code;
        public string Message;

        public BuildValidationItem(BuildValidationSeverity severity, string code, string message)
        {
            Severity = severity; Code = code; Message = message;
        }

        public override string ToString() => $"[{Severity}] {Code}: {Message}";
    }

    /// <summary>Result of <see cref="GameCoreBuildRunner.ValidateProfile"/>. Errors block the build; warnings do not.</summary>
    public sealed class BuildValidationReport
    {
        public readonly List<BuildValidationItem> Items = new List<BuildValidationItem>(16);
        public GameCoreBuildProfileSO Profile;

        public int ErrorCount { get { int n = 0; foreach (var i in Items) if (i.Severity == BuildValidationSeverity.Error) n++; return n; } }
        public int WarningCount { get { int n = 0; foreach (var i in Items) if (i.Severity == BuildValidationSeverity.Warning) n++; return n; } }
        public bool CanBuild => ErrorCount == 0;

        public void Pass(string code, string message) => Items.Add(new BuildValidationItem(BuildValidationSeverity.Pass, code, message));
        public void Warn(string code, string message) => Items.Add(new BuildValidationItem(BuildValidationSeverity.Warning, code, message));
        public void Error(string code, string message) => Items.Add(new BuildValidationItem(BuildValidationSeverity.Error, code, message));

        public bool Has(string code)
        {
            foreach (var i in Items) if (i.Code == code && i.Severity != BuildValidationSeverity.Pass) return true;
            return false;
        }

        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append("Build validation '").Append(Profile != null ? Profile.ProfileName : "?").Append("': ")
              .Append(ErrorCount).Append(" error(s), ").Append(WarningCount).Append(" warning(s)");
            foreach (var i in Items)
                if (i.Severity != BuildValidationSeverity.Pass) sb.Append("\n  ").Append(i);
            return sb.ToString();
        }
    }
}
#endif
