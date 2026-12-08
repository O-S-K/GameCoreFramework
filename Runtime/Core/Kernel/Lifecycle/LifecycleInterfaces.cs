using System.Threading;
using Cysharp.Threading.Tasks;

namespace GameCore.Kernel
{
    /// <summary>
    /// Optional ordering hint for initializable and tickable services. Lower value runs first.
    /// </summary>
    public interface IPrioritized
    {
        int Priority { get; }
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
    /// Gameplay tick affected by TimeScale and Pause.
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
}
