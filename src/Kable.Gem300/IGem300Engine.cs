namespace Kable.Gem300;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Kable.Gem300.E39;
using Kable.Gem300.E40;
using Kable.Gem300.E87;
using Kable.Gem300.E90;
using Kable.Gem300.E94;
using Kable.Gem300.Tracking;

/// <summary>
/// Unified SEMI GEM300 equipment facade composing E30 GEM and E39/E87/E40/E94/E90/E116/E157 services.
/// </summary>
public interface IGem300Engine : IAsyncDisposable
{
    Gem300Options Options { get; }
    IGemEngine Gem { get; }
    IE39ObjectStore ObjectStore { get; }
    E39ObjectServiceManager E39 { get; }
    E87CarrierManager E87 { get; }
    E40ProcessJobManager E40 { get; }
    E94ControlJobManager E94 { get; }
    E90SubstrateManager E90 { get; }
    E116EptTracker E116 { get; }
    E157MptTracker E157 { get; }

    Task StartAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);

    void RegisterHandlers();

    GemModelApplyResult ApplyModel(
        GemModelDocument document,
        Func<GemModelRemoteCommand, Func<GemRemoteCommandRequest, CancellationToken, Task<GemRemoteCommandResult>>>? commandHandlerFactory = null);
}
