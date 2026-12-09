using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace GameCore.Kernel
{
    public interface IBootStep
    {
        string Name { get; }
        float Weight { get; }
        int MaxRetries { get; }
        UniTask ExecuteAsync(IProgress<float> progress, CancellationToken ct);
    }

    /// <summary>
    /// Optional extended contract for boot steps that require per-step timeout protection
    /// or fail-soft behavior (e.g. external SDK init, remote config fetch, analytics).
    /// Existing IBootStep implementations remain 100% compatible.
    /// </summary>
    public interface ITimedBootStep : IBootStep
    {
        /// <summary>Maximum allowed seconds before the step times out. &lt;= 0 means no timeout.</summary>
        float TimeoutSeconds { get; }

        /// <summary>If true, a timeout or exception logs a warning and allows boot to continue.</summary>
        bool IsOptional { get; }
    }

    public enum BootStepStatus
    {
        Succeeded = 0,
        TimedOut = 1,
        FailedOptional = 2,
        FailedCritical = 3,
        Cancelled = 4
    }

    public readonly struct BootStepResult
    {
        public readonly string Name;
        public readonly BootStepStatus Status;
        public readonly double ElapsedMilliseconds;
        public readonly string ErrorMessage;

        public BootStepResult(string name, BootStepStatus status, double elapsedMs, string errorMessage = null)
        {
            Name = name;
            Status = status;
            ElapsedMilliseconds = elapsedMs;
            ErrorMessage = errorMessage;
        }
    }

    public sealed class BootReport
    {
        private readonly List<BootStepResult> _steps = new(16);

        public IReadOnlyList<BootStepResult> Steps => _steps;
        public double TotalMilliseconds { get; internal set; }

        public bool HasWarnings
        {
            get
            {
                for (int i = 0; i < _steps.Count; i++)
                {
                    var s = _steps[i].Status;
                    if (s == BootStepStatus.TimedOut || s == BootStepStatus.FailedOptional)
                        return true;
                }
                return false;
            }
        }

        public bool Succeeded
        {
            get
            {
                for (int i = 0; i < _steps.Count; i++)
                {
                    var s = _steps[i].Status;
                    if (s == BootStepStatus.FailedCritical || s == BootStepStatus.Cancelled)
                        return false;
                }
                return true;
            }
        }

        internal void Add(BootStepResult result)
        {
            lock (_steps)
            {
                _steps.Add(result);
            }
        }

        public string ToSummaryString()
        {
            var sb = new StringBuilder(256);
            sb.Append($"BootReport: {(Succeeded ? "OK" : "FAILED")} ({TotalMilliseconds:0.0} ms, {_steps.Count} steps)");
            for (int i = 0; i < _steps.Count; i++)
            {
                var r = _steps[i];
                sb.AppendLine();
                sb.Append($"  - {r.Name}: {r.Status} ({r.ElapsedMilliseconds:0.0} ms)");
                if (!string.IsNullOrEmpty(r.ErrorMessage))
                    sb.Append($" [{r.ErrorMessage}]");
            }
            return sb.ToString();
        }
    }

    public sealed class DelegateBootStep : ITimedBootStep
    {
        private readonly Func<IProgress<float>, CancellationToken, UniTask> _action;

        public string Name { get; }
        public float Weight { get; }
        public int MaxRetries { get; }
        public float TimeoutSeconds { get; }
        public bool IsOptional { get; }

        public DelegateBootStep(
            string name,
            Func<IProgress<float>, CancellationToken, UniTask> action,
            float weight = 1f,
            int maxRetries = 0,
            float timeoutSeconds = 0f,
            bool isOptional = false)
        {
            Name = name;
            _action = action ?? throw new ArgumentNullException(nameof(action));
            Weight = weight > 0f ? weight : 1f;
            MaxRetries = Math.Max(0, maxRetries);
            TimeoutSeconds = timeoutSeconds > 0f ? timeoutSeconds : 0f;
            IsOptional = isOptional;
        }

        public UniTask ExecuteAsync(IProgress<float> progress, CancellationToken ct) => _action(progress, ct);
    }

    /// <summary>
    /// Runs multiple independent IBootSteps concurrently (e.g. Load Save + Prewarm Audio + External SDK Init)
    /// while reporting combined weighted progress and enforcing individual step timeouts/fail-soft policies.
    /// </summary>
    public sealed class ParallelBootStep : IBootStep
    {
        private readonly IBootStep[] _steps;

        public string Name { get; }
        public float Weight { get; }
        public int MaxRetries => 0;

        public ParallelBootStep(string name, params IBootStep[] steps)
        {
            Name = name;
            _steps = steps ?? Array.Empty<IBootStep>();
            float total = 0f;
            for (int i = 0; i < _steps.Length; i++) total += _steps[i].Weight;
            Weight = total > 0f ? total : 1f;
        }

        public UniTask ExecuteAsync(IProgress<float> progress, CancellationToken ct)
            => ExecuteInternalAsync(progress, null, null, ct);

        internal async UniTask ExecuteInternalAsync(
            IProgress<float> progress,
            BootReport report,
            ILogService log,
            CancellationToken ct)
        {
            if (_steps.Length == 0)
            {
                progress?.Report(1f);
                return;
            }

            var stepProgress = new float[_steps.Length];
            var tasks = new UniTask[_steps.Length];

            for (int i = 0; i < _steps.Length; i++)
            {
                int index = i;
                var step = _steps[index];
                var localProgress = Cysharp.Threading.Tasks.Progress.Create<float>(p =>
                {
                    stepProgress[index] = Clamp01(p);
                    float weightedSum = 0f;
                    for (int k = 0; k < _steps.Length; k++)
                        weightedSum += stepProgress[k] * _steps[k].Weight;
                    progress?.Report(weightedSum / Weight);
                });

                tasks[index] = RunWithRetryAsync(step, localProgress, report, log, ct);
            }

            await UniTask.WhenAll(tasks);
            progress?.Report(1f);
        }

        internal static float Clamp01(float value) => value < 0f ? 0f : (value > 1f ? 1f : value);

        internal static UniTask RunWithRetryAsync(IBootStep step, IProgress<float> progress, CancellationToken ct)
            => RunWithRetryAsync(step, progress, null, null, ct);

        internal static async UniTask RunWithRetryAsync(
            IBootStep step,
            IProgress<float> progress,
            BootReport report,
            ILogService log,
            CancellationToken ct)
        {
            if (step is ParallelBootStep parallel)
            {
                await parallel.ExecuteInternalAsync(progress, report, log, ct);
                return;
            }

            float timeoutSeconds = step is ITimedBootStep timed ? timed.TimeoutSeconds : 0f;
            bool isOptional = step is ITimedBootStep timedOpt && timedOpt.IsOptional;

            var sw = Stopwatch.StartNew();
            int attempt = 0;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                CancellationTokenSource timeoutCts = null;
                CancellationTokenSource linkedCts = null;

                try
                {
                    CancellationToken effectiveCt = ct;
                    if (timeoutSeconds > 0f)
                    {
                        timeoutCts = new CancellationTokenSource();
                        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                        linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
                        effectiveCt = linkedCts.Token;
                    }

                    await step.ExecuteAsync(progress, effectiveCt);
                    sw.Stop();
                    progress?.Report(1f);
                    report?.Add(new BootStepResult(step.Name, BootStepStatus.Succeeded, sw.Elapsed.TotalMilliseconds));
                    return;
                }
                catch (OperationCanceledException) when (timeoutCts != null && timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    if (attempt < step.MaxRetries)
                    {
                        attempt++;
                        await UniTask.Delay(TimeSpan.FromMilliseconds(300 * attempt), DelayType.UnscaledDeltaTime, cancellationToken: ct);
                        continue;
                    }

                    sw.Stop();
                    string msg = $"Timed out after {timeoutSeconds:0.##}s";
                    if (isOptional)
                    {
                        log?.Warn($"Optional boot step '{step.Name}' {msg}. Continuing boot.", "Boot");
                        progress?.Report(1f);
                        report?.Add(new BootStepResult(step.Name, BootStepStatus.TimedOut, sw.Elapsed.TotalMilliseconds, msg));
                        return;
                    }

                    report?.Add(new BootStepResult(step.Name, BootStepStatus.FailedCritical, sw.Elapsed.TotalMilliseconds, msg));
                    throw new TimeoutException($"[GameCore.Boot] Critical boot step '{step.Name}' {msg}.");
                }
                catch (OperationCanceledException)
                {
                    sw.Stop();
                    report?.Add(new BootStepResult(step.Name, BootStepStatus.Cancelled, sw.Elapsed.TotalMilliseconds, "Cancelled"));
                    throw;
                }
                catch (Exception ex)
                {
                    if (attempt < step.MaxRetries)
                    {
                        attempt++;
                        await UniTask.Delay(TimeSpan.FromMilliseconds(300 * attempt), DelayType.UnscaledDeltaTime, cancellationToken: ct);
                        continue;
                    }

                    sw.Stop();
                    if (isOptional)
                    {
                        log?.Warn($"Optional boot step '{step.Name}' failed: {ex.Message}. Continuing boot.", "Boot");
                        progress?.Report(1f);
                        report?.Add(new BootStepResult(step.Name, BootStepStatus.FailedOptional, sw.Elapsed.TotalMilliseconds, ex.Message));
                        return;
                    }

                    report?.Add(new BootStepResult(step.Name, BootStepStatus.FailedCritical, sw.Elapsed.TotalMilliseconds, ex.Message));
                    throw;
                }
                finally
                {
                    linkedCts?.Dispose();
                    timeoutCts?.Dispose();
                }
            }
        }
    }

    public readonly struct BootProgressEvent : IEvent
    {
        public readonly string StepName;
        public readonly float Progress;

        public BootProgressEvent(string stepName, float progress)
        {
            StepName = stepName;
            Progress = progress;
        }
    }

    /// <summary>
    /// Deterministic weighted boot sequence supporting sequential steps, parallel groups, retries,
    /// per-step timeouts, fail-soft optional steps, progress reporting, and cold-start BootReport profiling.
    /// </summary>
    public sealed class AsyncBootPipeline
    {
        private readonly List<IBootStep> _steps = new(8);
        private readonly IEventBus _eventBus;
        private readonly ILogService _log;

        public BootReport LastReport { get; private set; }

        public AsyncBootPipeline(IEventBus eventBus = null, ILogService log = null)
        {
            _eventBus = eventBus;
            _log = log;
        }

        public AsyncBootPipeline AddStep(IBootStep step)
        {
            if (step != null) _steps.Add(step);
            return this;
        }

        public AsyncBootPipeline AddStep(
            string name,
            Func<IProgress<float>, CancellationToken, UniTask> action,
            float weight = 1f,
            int maxRetries = 0,
            float timeoutSeconds = 0f,
            bool isOptional = false)
        {
            _steps.Add(new DelegateBootStep(name, action, weight, maxRetries, timeoutSeconds, isOptional));
            return this;
        }

        public AsyncBootPipeline AddParallel(string groupName, params IBootStep[] steps)
        {
            _steps.Add(new ParallelBootStep(groupName, steps));
            return this;
        }

        public UniTask RunAsync(IProgress<float> totalProgress = null, CancellationToken ct = default)
            => RunWithReportAsync(totalProgress, ct).AsUniTask();

        public async UniTask<BootReport> RunWithReportAsync(IProgress<float> totalProgress = null, CancellationToken ct = default)
        {
            var report = new BootReport();
            LastReport = report;
            var totalSw = Stopwatch.StartNew();

            if (_steps.Count == 0)
            {
                totalSw.Stop();
                report.TotalMilliseconds = totalSw.Elapsed.TotalMilliseconds;
                totalProgress?.Report(1f);
                return report;
            }

            float totalWeight = 0f;
            for (int i = 0; i < _steps.Count; i++) totalWeight += _steps[i].Weight;
            if (totalWeight <= 0f) totalWeight = 1f;

            float completedWeight = 0f;

            try
            {
                for (int i = 0; i < _steps.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var step = _steps[i];
                    _log?.Info($"Boot step started: {step.Name}", "Boot");

                    float baseWeight = completedWeight;
                    var stepProgress = Cysharp.Threading.Tasks.Progress.Create<float>(p =>
                    {
                        float overall = Clamp01((baseWeight + Clamp01(p) * step.Weight) / totalWeight);
                        totalProgress?.Report(overall);
                        _eventBus?.Publish(new BootProgressEvent(step.Name, overall), sticky: true);
                    });

                    await ParallelBootStep.RunWithRetryAsync(step, stepProgress, report, _log, ct);
                    completedWeight += step.Weight;
                }

                totalSw.Stop();
                report.TotalMilliseconds = totalSw.Elapsed.TotalMilliseconds;
                totalProgress?.Report(1f);
                _eventBus?.Publish(new BootProgressEvent("Complete", 1f), sticky: true);
                return report;
            }
            catch
            {
                totalSw.Stop();
                report.TotalMilliseconds = totalSw.Elapsed.TotalMilliseconds;
                throw;
            }
        }

        private static float Clamp01(float value) => ParallelBootStep.Clamp01(value);
    }
}
