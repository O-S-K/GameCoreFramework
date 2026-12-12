using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.Storage;
using UnityEngine;

namespace GameCore.Samples.QuickStart
{
    /// <summary>Events are structs, so publishing one allocates nothing.</summary>
    public struct CoinsChanged : IEvent
    {
        public int Total;
    }

    [Serializable]
    public sealed class QuickStartSave
    {
        public int Coins;
    }

    /// <summary>
    /// A plain C# service. Its dependencies arrive through the constructor, and because it implements
    /// <see cref="ITickable"/> the container ticks it every frame: no MonoBehaviour.Update needed.
    /// </summary>
    public sealed class CoinService : ITickable
    {
        private readonly IEventBus _events;
        private float _timer;

        public int Coins { get; private set; }

        public CoinService(IEventBus events)
        {
            _events = events;
        }

        public void SetCoins(int coins)
        {
            Coins = coins;
            _events.Publish(new CoinsChanged { Total = Coins });
        }

        public void Tick(float deltaTime)
        {
            _timer += deltaTime;
            if (_timer < 1f) return;
            _timer -= 1f;
            SetCoins(Coins + 1); // earn one coin per second
        }
    }

    /// <summary>
    /// The whole setup: create an empty scene, add an empty GameObject, add this component, press Play.
    /// Watch the Console: coins go up once a second and are saved every 5 coins. Stop and Play again: the count resumes.
    /// </summary>
    public sealed class QuickStartBootstrapper : AppBootstrapper
    {
        private const string SaveKey = "quickstart";
        private IDisposable _subscription;

        // 1) Say what exists. Logging, ticking, time and the event bus are registered for you.
        protected override void ConfigureRoot(ServiceContainer container)
        {
            container.Install(new StorageModuleInstaller()); // adds Core.Storage (no encryption passphrase in this sample)
            container.Register<CoinService>();               // constructor dependencies are resolved automatically
        }

        // 2) Use it. Runs once every service is created and initialized.
        protected override async UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)
        {
            var coins = Core.Get<CoinService>();

            QuickStartSave save = await Core.Storage.LoadAsync(SaveKey, new QuickStartSave(), ct: ct);
            coins.SetCoins(save.Coins);
            Debug.Log($"[QuickStart] Loaded {save.Coins} coin(s).");

            _subscription = Core.Events.Subscribe<CoinsChanged>(e =>
            {
                Debug.Log($"[QuickStart] Coins: {e.Total}");
                if (e.Total % 5 == 0)
                    Core.Storage.SaveAsync(SaveKey, new QuickStartSave { Coins = e.Total }).Forget();
            });
        }

        protected override void OnDestroy()
        {
            _subscription?.Dispose();
            base.OnDestroy();
        }
    }
}
