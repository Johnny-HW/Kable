namespace Microsoft.Extensions.DependencyInjection;

using System;
using System.Linq;
using Kable.Eda;
using Kable.Eda.E132;
using Kable.Eda.E134;
using Kable.Gem;
using Kable.Gem.Abstractions;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

/// <summary>
/// Dependency injection registration extensions for SEMI Interface A / EDA services.
/// </summary>
public static class EdaServiceCollectionExtensions
{
    public static IServiceCollection AddKableEda(
        this IServiceCollection services,
        Action<EdaOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (configure is not null)
        {
            services.Configure(configure);
        }
        else
        {
            services.AddOptions<EdaOptions>();
        }

        services.TryAddSingleton<EdaOutboundNotifier>();
        DecorateGemTransport(services);

        services.TryAddSingleton(sp =>
        {
            EdaOptions options = sp.GetRequiredService<IOptions<EdaOptions>>().Value;
            options.NormalizeAndValidate();
            return new E132SessionManager(options.E132);
        });

        services.TryAddSingleton(sp =>
        {
            EdaOptions options = sp.GetRequiredService<IOptions<EdaOptions>>().Value;
            options.NormalizeAndValidate();
            E132SessionManager sessions = sp.GetRequiredService<E132SessionManager>();
            return new E134DataCollectionManager(sessions, options: options.E134);
        });

        services.TryAddSingleton(sp =>
        {
            IGemEngine engine = sp.GetRequiredService<IGemEngine>();
            E134DataCollectionManager dcp = sp.GetRequiredService<E134DataCollectionManager>();
            EdaOutboundNotifier notifier = sp.GetRequiredService<EdaOutboundNotifier>();
            return new EdaGemBridge(engine, dcp, notifier);
        });

        services.TryAddSingleton(sp =>
        {
            EdaOptions options = sp.GetRequiredService<IOptions<EdaOptions>>().Value;
            IGemEngine? engine = sp.GetService<IGemEngine>();
            E132SessionManager sessions = sp.GetRequiredService<E132SessionManager>();
            E134DataCollectionManager dcp = sp.GetRequiredService<E134DataCollectionManager>();
            EdaGemBridge? bridge = engine is not null ? sp.GetRequiredService<EdaGemBridge>() : null;
            return new EdaServiceHost(options, engine, sessions, dcp, bridge);
        });

        return services;
    }

    private static void DecorateGemTransport(IServiceCollection services)
    {
        ServiceDescriptor? existing = services.LastOrDefault(static d => d.ServiceType == typeof(IGemTransport));
        if (existing is null)
        {
            return;
        }

        _ = services.Remove(existing);
        services.AddSingleton<IGemTransport>(sp =>
        {
            EdaOptions options = sp.GetRequiredService<IOptions<EdaOptions>>().Value;
            EdaOutboundNotifier notifier = sp.GetRequiredService<EdaOutboundNotifier>();
            (IGemTransport inner, bool ownsInner) = ResolveInnerTransport(sp, existing);
            return options.AutoObserveGemTransport
                ? new EdaObservingGemTransport(inner, notifier, ownsInner)
                : inner;
        });
    }

    private static (IGemTransport Transport, bool OwnsInner) ResolveInnerTransport(
        IServiceProvider sp,
        ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is IGemTransport instance)
        {
            return (instance, false);
        }

        if (descriptor.ImplementationFactory is not null)
        {
            return ((IGemTransport)descriptor.ImplementationFactory(sp), true);
        }

        if (descriptor.ImplementationType is not null)
        {
            return ((IGemTransport)ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType), true);
        }

        throw new InvalidOperationException("Unable to resolve inner IGemTransport registration for EDA observation.");
    }
}
