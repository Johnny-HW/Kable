namespace Microsoft.Extensions.DependencyInjection;

using System;
using Kable.Gem;
using Kable.Gem300;
using Kable.Gem300.Abstractions;
using Kable.Gem300.E39;
using Kable.Gem300.E87;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

/// <summary>
/// Dependency injection registration extensions for SEMI GEM300 (E39 OSS and E87 CMS) services.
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

        return services;
    }
}
