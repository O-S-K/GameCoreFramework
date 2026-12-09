using GameCore.Abstractions;
using GameCore.Kernel;

namespace GameCore.Performance
{
    public sealed class PerformanceModuleInstaller : IModuleInstaller
    {
        private readonly PerformanceProfileSO _profile;

        public PerformanceModuleInstaller(PerformanceProfileSO profile = null)
        {
            _profile = profile;
        }

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<IPerformanceService>(c =>
            {
                c.TryResolve<IEventBus>(out var bus);
                c.TryResolve<ILogService>(out var log);
                c.TryResolve<ITickService>(out var tick);
                return new PerformanceService(_profile, bus, log, tick);
            });
        }
    }
}
