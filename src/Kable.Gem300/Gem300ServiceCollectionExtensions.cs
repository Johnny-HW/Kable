namespace Microsoft.Extensions.DependencyInjection;

using System;
using Kable.Gem;
using Kable.Gem300;
using Kable.Gem300.Abstractions;
using Kable.Gem300.E39;
using Kable.Gem300.E40;
using Kable.Gem300.E87;
using Kable.Gem300.E90;
using Kable.Gem300.E94;
using Kable.Gem300.Tracking;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

/// <summary>
/// Dependency injection registration extensions for SEMI GEM300 services and <see cref="IGem300Engine"/>.
/// </summary>
public static class Gem300ServiceCollectionExtensions
{
    public static IServiceCollection AddKableGem300(
        this IServiceCollection services,
        Action<Gem300Options>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (configure is not null)
        {
            services.Configure(configure);
        }
        else
        {
            services.AddOptions<Gem300Options>();
        }

        services.TryAddSingleton<IE39ObjectStore, InMemoryE39ObjectStore>();
        services.TryAddSingleton<IGem300EventPublisher>(sp =>
        {
            IGemEngine? engine = sp.GetService<IGemEngine>();
            return engine is not null
                ? new GemEngineEventPublisher(engine)
                : NullGem300EventPublisher.Instance;
        });

        services.TryAddSingleton(sp =>
        {
            Gem300Options options = sp.GetRequiredService<IOptions<Gem300Options>>().Value;
            IE39ObjectStore store = sp.GetRequiredService<IE39ObjectStore>();
            var manager = new E39ObjectServiceManager(store, options.TimeProvider);
            if (options.AutoRegisterHandlers && sp.GetService<IGemEngine>() is { } engine)
            {
                manager.RegisterHandlers(engine.Router);
            }

            return manager;
        });

        services.TryAddSingleton(sp =>
        {
            Gem300Options options = sp.GetRequiredService<IOptions<Gem300Options>>().Value;
            IE39ObjectStore store = sp.GetRequiredService<IE39ObjectStore>();
            IGem300EventPublisher publisher = sp.GetRequiredService<IGem300EventPublisher>();
            var manager = new E87CarrierManager(store, publisher, options.E87);
            if (options.AutoRegisterHandlers && sp.GetService<IGemEngine>() is { } engine)
            {
                manager.RegisterHandlers(engine.Router);
            }

            return manager;
        });

        services.TryAddSingleton(sp =>
        {
            Gem300Options options = sp.GetRequiredService<IOptions<Gem300Options>>().Value;
            IE39ObjectStore store = sp.GetRequiredService<IE39ObjectStore>();
            IGem300EventPublisher publisher = sp.GetRequiredService<IGem300EventPublisher>();
            E87CarrierManager? carriers = sp.GetService<E87CarrierManager>();
            var manager = new E40ProcessJobManager(store, publisher, options.E40, carriers, options.TimeProvider);
            if (options.AutoRegisterHandlers && sp.GetService<IGemEngine>() is { } engine)
            {
                manager.RegisterHandlers(engine.Router);
            }

            return manager;
        });

        services.TryAddSingleton(sp =>
        {
            Gem300Options options = sp.GetRequiredService<IOptions<Gem300Options>>().Value;
            E39ObjectServiceManager objectServices = sp.GetRequiredService<E39ObjectServiceManager>();
            E40ProcessJobManager processJobs = sp.GetRequiredService<E40ProcessJobManager>();
            E87CarrierManager? carriers = sp.GetService<E87CarrierManager>();
            IGemEngine? engine = sp.GetService<IGemEngine>();
            return new E94ControlJobManager(objectServices, processJobs, carriers, engine, options.E94, options.TimeProvider);
        });

        services.TryAddSingleton(sp =>
        {
            Gem300Options options = sp.GetRequiredService<IOptions<Gem300Options>>().Value;
            IE39ObjectStore store = sp.GetRequiredService<IE39ObjectStore>();
            IGem300EventPublisher publisher = sp.GetRequiredService<IGem300EventPublisher>();
            return new E90SubstrateManager(store, publisher, options.TimeProvider);
        });

        services.TryAddSingleton(sp =>
        {
            Gem300Options options = sp.GetRequiredService<IOptions<Gem300Options>>().Value;
            IGem300EventPublisher publisher = sp.GetRequiredService<IGem300EventPublisher>();
            return new E116EptTracker(publisher, timeProvider: options.TimeProvider);
        });

        services.TryAddSingleton(sp =>
        {
            Gem300Options options = sp.GetRequiredService<IOptions<Gem300Options>>().Value;
            IGem300EventPublisher publisher = sp.GetRequiredService<IGem300EventPublisher>();
            return new E157MptTracker(publisher, timeProvider: options.TimeProvider);
        });

        services.TryAddSingleton(sp =>
        {
            Gem300Options options = sp.GetRequiredService<IOptions<Gem300Options>>().Value;
            return new Gem300Engine(
                sp.GetRequiredService<IGemEngine>(),
                sp.GetRequiredService<IE39ObjectStore>(),
                sp.GetRequiredService<E39ObjectServiceManager>(),
                sp.GetRequiredService<E87CarrierManager>(),
                sp.GetRequiredService<E40ProcessJobManager>(),
                sp.GetRequiredService<E94ControlJobManager>(),
                sp.GetRequiredService<E90SubstrateManager>(),
                sp.GetRequiredService<E116EptTracker>(),
                sp.GetRequiredService<E157MptTracker>(),
                options,
                ownsGemEngine: false);
        });

        services.TryAddSingleton<IGem300Engine>(sp => sp.GetRequiredService<Gem300Engine>());
        return services;
    }
}
