namespace Kable.Gem300;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Kable.Gem300.Abstractions;
using Kable.Gem300.E39;
using Kable.Gem300.E40;
using Kable.Gem300.E87;
using Kable.Gem300.E90;
using Kable.Gem300.E94;
using Kable.Gem300.Tracking;

/// <summary>
/// Unified SEMI GEM300 equipment engine composing <see cref="IGemEngine"/> and all GEM300 service managers.
/// </summary>
public sealed class Gem300Engine : IGem300Engine
{
    private readonly bool _ownsGemEngine;
    private int _handlersAttached;
    private int _disposed;

    public Gem300Engine(
        IGemEngine gem,
        Gem300Options? options = null,
        bool ownsGemEngine = false)
    {
        Gem = gem ?? throw new ArgumentNullException(nameof(gem));
        Options = options ?? new Gem300Options();
        _ownsGemEngine = ownsGemEngine;

        ObjectStore = new InMemoryE39ObjectStore();
        var publisher = new GemEngineEventPublisher(gem);
        E39 = new E39ObjectServiceManager(ObjectStore, Options.TimeProvider);
        E87 = new E87CarrierManager(ObjectStore, publisher, Options.E87);
        E40 = new E40ProcessJobManager(ObjectStore, publisher, Options.E40, E87, Options.TimeProvider);
        E94 = new E94ControlJobManager(E39, E40, E87, gem, Options.E94, Options.TimeProvider);
        E90 = new E90SubstrateManager(ObjectStore, publisher, Options.TimeProvider);
        E116 = new E116EptTracker(publisher, timeProvider: Options.TimeProvider);
        E157 = new E157MptTracker(publisher, timeProvider: Options.TimeProvider);

        if (Options.AutoRegisterHandlers)
        {
            RegisterHandlers();
        }
    }

    public Gem300Engine(
        IGemEngine gem,
        IE39ObjectStore objectStore,
        E39ObjectServiceManager e39,
        E87CarrierManager e87,
        E40ProcessJobManager e40,
        E94ControlJobManager e94,
        E90SubstrateManager e90,
        E116EptTracker e116,
        E157MptTracker e157,
        Gem300Options? options = null,
        bool ownsGemEngine = false)
    {
        Gem = gem ?? throw new ArgumentNullException(nameof(gem));
        ObjectStore = objectStore ?? throw new ArgumentNullException(nameof(objectStore));
        E39 = e39 ?? throw new ArgumentNullException(nameof(e39));
        E87 = e87 ?? throw new ArgumentNullException(nameof(e87));
        E40 = e40 ?? throw new ArgumentNullException(nameof(e40));
        E94 = e94 ?? throw new ArgumentNullException(nameof(e94));
        E90 = e90 ?? throw new ArgumentNullException(nameof(e90));
        E116 = e116 ?? throw new ArgumentNullException(nameof(e116));
        E157 = e157 ?? throw new ArgumentNullException(nameof(e157));
        Options = options ?? new Gem300Options();
        _ownsGemEngine = ownsGemEngine;

        if (Options.AutoRegisterHandlers)
        {
            RegisterHandlers();
        }
    }

    public Gem300Options Options { get; }
    public IGemEngine Gem { get; }
    public IE39ObjectStore ObjectStore { get; }
    public E39ObjectServiceManager E39 { get; }
    public E87CarrierManager E87 { get; }
    public E40ProcessJobManager E40 { get; }
    public E94ControlJobManager E94 { get; }
    public E90SubstrateManager E90 { get; }
    public E116EptTracker E116 { get; }
    public E157MptTracker E157 { get; }

    public Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return Gem.StartAsync(ct);
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return Gem.StopAsync(ct);
    }

    public void RegisterHandlers()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.Exchange(ref _handlersAttached, 1) != 0)
        {
            return;
        }

        E39.RegisterHandlers(Gem.Router);
        E87.RegisterHandlers(Gem.Router);
        E40.RegisterHandlers(Gem.Router);
    }

    public GemModelApplyResult ApplyModel(
        GemModelDocument document,
        Func<GemModelRemoteCommand, Func<GemRemoteCommandRequest, CancellationToken, Task<GemRemoteCommandResult>>>? commandHandlerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        GemModelApplyResult result = GemModelApplier.Apply(document, Gem, commandHandlerFactory);
        if (document.Gem300 is { } metadata)
        {
            ApplyGem300Metadata(metadata);
        }

        return result;
    }

    [SuppressMessage(
        "IDisposableAnalyzers.Correctness",
        "IDISP007:Don't dispose injected",
        Justification = "Disposes IGemEngine only when owned by this Gem300Engine instance.")]
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_ownsGemEngine)
        {
            await Gem.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void ApplyGem300Metadata(Gem300ModelMetadata metadata)
    {
        for (int i = 0; i < metadata.ObjectTypes.Count; i++)
        {
            Gem300ObjectTypeMetadata objectType = metadata.ObjectTypes[i];
            if (ObjectStore.TryGetObjectType(objectType.TypeName, out _))
            {
                continue;
            }

            int attrCount = objectType.Attributes?.Count ?? 0;
            var attrs = new E39AttributeDefinition[attrCount];
            for (int j = 0; j < attrCount; j++)
            {
                attrs[j] = new E39AttributeDefinition(objectType.Attributes![j]);
            }

            E39.RegisterObjectType(objectType.TypeName, attrs);
        }

        for (int i = 0; i < metadata.LoadPorts.Count; i++)
        {
            Gem300LoadPortMetadata lp = metadata.LoadPorts[i];
            if (!E87.TryGetLoadPort(lp.PortNumber, out E87LoadPortStateMachine? port))
            {
                port = E87.RegisterLoadPort(lp.PortNumber, lp.PortId);
            }

            if (Enum.TryParse<E87AccessMode>(lp.AccessMode, ignoreCase: true, out E87AccessMode mode))
            {
                port.TrySetAccessMode(mode, nameof(ApplyModel));
            }

            if (lp.Capacity > 0 && i == 0)
            {
                E87.Options.DefaultSlotCapacity = lp.Capacity;
            }

            if (!E90.TryGetLocation(lp.PortId, out _))
            {
                E90.RegisterLocation(lp.PortId, "LoadPort");
            }
        }

        for (int i = 0; i < metadata.ProcessModules.Count; i++)
        {
            Gem300ProcessModuleMetadata pm = metadata.ProcessModules[i];
            if (!E90.TryGetLocation(pm.ModuleId, out _))
            {
                E90.RegisterLocation(pm.ModuleId, "ProcessModule");
            }
        }
    }
}
