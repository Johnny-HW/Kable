namespace Microsoft.Extensions.DependencyInjection;

using System;
using Kable.Gem;
using Kable.Gem.Abstractions;
using Kable.Gem.Recipes;
using Kable.Gem.Routing;
using Kable.Gem.Spooling;
using Kable.Gem.Transports;
using Kable.Hsms;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// Dependency injection registration extensions for SEMI E30 <see cref="IGemEngine"/> and <see cref="GemEngine"/>.
/// </summary>
public static class GemServiceCollectionExtensions
{
    public static IServiceCollection AddKableGem(
        this IServiceCollection services,
        Action<GemOptions>? configureGem = null,
        Action<HsmsOptions>? configureHsms = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (configureGem is not null)
        {
            services.Configure(configureGem);
        }
        else
        {
            services.AddOptions<GemOptions>();
        }

        if (configureHsms is not null)
        {
            services.Configure(configureHsms);
        }
        else
        {
            services.AddOptions<HsmsOptions>();
        }

        services.TryAddSingleton<IGemSpoolStore>(sp =>
        {
            GemOptions options = sp.GetRequiredService<IOptions<GemOptions>>().Value;
            return string.IsNullOrWhiteSpace(options.SpoolDatabasePath)
                ? new InMemoryGemSpoolStore(options)
                : new SqliteGemSpoolStore(options);
        });

        services.TryAddSingleton<IGemRecipeStore, InMemoryGemRecipeStore>();

        services.TryAddSingleton<IGemTransport>(sp =>
        {
            HsmsOptions hsmsOptions = sp.GetRequiredService<IOptions<HsmsOptions>>().Value;
            ILogger<HsmsServer>? logger = sp.GetService<ILogger<HsmsServer>>();
            return new HsmsServerGemTransport(hsmsOptions, logger);
        });

        services.TryAddSingleton<GemEngine>(sp =>
        {
            IGemTransport transport = sp.GetRequiredService<IGemTransport>();
            IOptions<GemOptions> gemOptions = sp.GetRequiredService<IOptions<GemOptions>>();
            IGemSpoolStore spoolStore = sp.GetRequiredService<IGemSpoolStore>();
            IGemRecipeStore recipeStore = sp.GetRequiredService<IGemRecipeStore>();
            ILogger<GemEngine>? logger = sp.GetService<ILogger<GemEngine>>();
            ILogger<GemStreamRouter>? routerLogger = sp.GetService<ILogger<GemStreamRouter>>();

            return new GemEngine(
                transport,
                gemOptions,
                spoolStore,
                recipeStore,
                ownsTransport: false,
                logger: logger,
                routerLogger: routerLogger);
        });

        services.TryAddSingleton<IGemEngine>(sp => sp.GetRequiredService<GemEngine>());
        return services;
    }
}
