using System;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace GameCore.Kernel
{
    /// <summary>
    /// Logical update channels allowing selective Pause and TimeScale (e.g. Bullet-Time on Enemy while Player runs 1x,
    /// or pausing Gameplay during Cutscene while Camera &amp; VFX continue updating).
    /// </summary>
    public enum TickGroup : byte
    {
        Default = 0,
        Gameplay = 1,
        Player = 2,
        Enemy = 3,
        Camera = 4,
        Vfx = 5,
        UI = 6,
        Custom0 = 7,
        Custom1 = 8,
        Custom2 = 9
    }

    /// <summary>
    /// Optional ordering hint for initializable and tickable services. Lower value runs first.
    /// </summary>
    public interface IPrioritized
    {
        int Priority { get; }
    }

    /// <summary>
    /// Optional channel hint for tickable objects. Defaults to TickGroup.Default when not implemented.
    /// </summary>
    public interface ITickGrouped
    {
        TickGroup TickGroup { get; }
    }

    public interface IInitializable
    {
        void Initialize();
    }

    public interface IAsyncInitializable
    {
        UniTask InitializeAsync(CancellationToken ct);
    }

    /// <summary>
    /// Gameplay tick affected by global &amp; group TimeScale and Pause.
    /// </summary>
    public interface ITickable
    {
        void Tick(float deltaTime);
    }

    /// <summary>
    /// Real-time tick NOT affected by Gameplay Pause or TimeScale (UI animations, audio fades, debounce timers).
    /// </summary>
    public interface IUnscaledTickable
    {
        void UnscaledTick(float unscaledDeltaTime);
    }

    public interface IFixedTickable
    {
        void FixedTick(float fixedDeltaTime);
    }

    public interface ILateTickable
    {
        void LateTick(float deltaTime);
    }

    /// <summary>
    /// Centralized Update / Tick Management service (inspired by gilzoide/unity-update-manager + GameCore Groups &amp; Intervals).
    /// Eliminates per-MonoBehaviour Unity Update() interop overhead with zero per-frame heap allocations.
    /// </summary>
    public interface ITickService : IDisposable
    {
        bool IsPaused { get; set; }
        float TimeScale { get; set; }

        int TickableCount { get; }
        int UnscaledTickableCount { get; }
        int FixedTickableCount { get; }
        int LateTickableCount { get; }
        int IntervalTaskCount { get; }

        void SetGroupPaused(TickGroup group, bool paused);
        bool IsGroupPaused(TickGroup group);
        void SetGroupTimeScale(TickGroup group, float timeScale);
        float GetGroupTimeScale(TickGroup group);
        void ResetAllGroups();

        void Register(object candidate);
        void Unregister(object candidate);

        IDisposable SubscribeUpdate(Action<float> callback, TickGroup group = TickGroup.Default, int priority = 0);
        IDisposable SubscribeUnscaledUpdate(Action<float> callback, int priority = 0);
        IDisposable SubscribeFixedUpdate(Action<float> callback, TickGroup group = TickGroup.Default, int priority = 0);
        IDisposable SubscribeLateUpdate(Action<float> callback, TickGroup group = TickGroup.Default, int priority = 0);

        /// <summary>Runs callback every intervalSeconds (ideal for AI radar, cooldown checks, distant HUD updates).</summary>
        IDisposable Every(float intervalSeconds, Action<float> callback, bool unscaled = false, TickGroup group = TickGroup.Default);

        /// <summary>Runs callback every frameInterval frames (e.g. every 3 frames for low-priority logic).</summary>
        IDisposable EveryFrames(int frameInterval, Action<float> callback, bool unscaled = false, TickGroup group = TickGroup.Default);
    }
}
