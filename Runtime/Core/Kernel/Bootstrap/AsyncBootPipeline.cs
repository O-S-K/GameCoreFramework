using System;
using System.Collections.Generic;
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

    public sealed class DelegateBootStep : IBootStep
    {
        private readonly Func<IProgress<float>, CancellationToken, UniTask> _action;

        public string Name { get; }
        public float Weight { get; }
        public int MaxRetries { get; }

        public DelegateBootStep(string name, Func<IProgress<float>, CancellationToken, UniTask> action, float weight = 1f, int maxRetries = 0)
        {
            Name = name;
            _action = action ?? throw new ArgumentNullException(nameof(action));
            Weight = weight > 0f ? weight : 1f;
            MaxRetries = Math.Max(0, maxRetries);
        }

        public UniTask ExecuteAsync(IProgress<float> progress, CancellationToken ct) => _action(progress, ct);
    }

    /// <summary>
    /// Runs multiple independent IBootSteps concurrently (e.g. Load Save + Prewarm Audio + Load Config)
    /// while reporting combined weighted progress.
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

        public async UniTask ExecuteAsync(IProgress<float> progress, CancellationToken ct)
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

                tasks[index] = RunWithRetryAsync(step, localProgress, ct);
            }

            await UniTask.WhenAll(tasks);
            progress?.Report(1f);
        }

        internal static float Clamp01(float value) => value < 0f ? 0f : (value > 1f ? 1f : value);

        internal static async UniTask RunWithRetryAsync(IBootStep step, IProgress<float> progress, CancellationToken ct)
        {
            int attempt = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await step.ExecuteAsync(progress, ct);
                    progress?.Report(1f);
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    if (attempt >= step.MaxRetries) throw;
                    attempt++;
                    await UniTask.Delay(TimeSpan.FromMilliseconds(300 * attempt), DelayType.UnscaledDeltaTime, cancellationToken: ct);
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
    /// Deterministic weighted boot sequence supporting sequential steps, parallel groups, retries, and progress reporting.
    /// </summary>
    public sealed class AsyncBootPipeline
    {
        private readonly List<IBootStep> _steps = new(8);
        private readonly IEventBus _eventBus;
        private readonly ILogService _log;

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

        public AsyncBootPipeline AddStep(string name, Func<IProgress<float>, CancellationToken, UniTask> action, float weight = 1f, int maxRetries = 0)
        {
            _steps.Add(new DelegateBootStep(name, action, weight, maxRetries));
            return this;
        }

        public AsyncBootPipeline AddParallel(string groupName, params IBootStep[] steps)
        {
            _steps.Add(new ParallelBootStep(groupName, steps));
            return this;
        }

        public async UniTask RunAsync(IProgress<float> totalProgress = null, CancellationToken ct = default)
        {
            if (_steps.Count == 0)
            {
                totalProgress?.Report(1f);
                return;
            }

            float totalWeight = 0f;
            for (int i = 0; i < _steps.Count; i++) totalWeight += _steps[i].Weight;
            if (totalWeight <= 0f) totalWeight = 1f;

            float completedWeight = 0f;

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

                await ParallelBootStep.RunWithRetryAsync(step, stepProgress, ct);
                completedWeight += step.Weight;
            }

            totalProgress?.Report(1f);
            _eventBus?.Publish(new BootProgressEvent("Complete", 1f), sticky: true);
        }

        private static float Clamp01(float value) => ParallelBootStep.Clamp01(value);
    }
}
