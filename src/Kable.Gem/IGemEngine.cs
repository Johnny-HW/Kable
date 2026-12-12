namespace Kable.Gem;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Alarms;
using Kable.Gem.Commands;
using Kable.Gem.Data;
using Kable.Gem.Events;
using Kable.Gem.Legacy;
using Kable.Gem.Limits;
using Kable.Gem.Models;
using Kable.Gem.Recipes;
using Kable.Gem.Routing;
using Kable.Gem.Spooling;
using Kable.Gem.States;
using Kable.Gem.Terminal;
using Kable.Gem.Trace;
using Kable.Hsms.Secs2;

/// <summary>
/// Unified SEMI E30 GEM equipment engine coordinating all state machines, data, events, alarms, spooling, and routing.
/// </summary>
public interface IGemEngine : IAsyncDisposable
{
    GemOptions Options { get; }
    GemRoleBindingMap Roles { get; }
    GemStateMachine State { get; }
    GemVariableRegistry Variables { get; }
    GemEventManager Events { get; }
    GemAlarmManager Alarms { get; }
    GemRemoteCommandRouter Commands { get; }
    GemSpoolManager Spooling { get; }
    GemRecipeManager Recipes { get; }
    GemTerminalManager Terminal { get; }
    GemLimitsManager Limits { get; }
    GemClockService Clock { get; }
    GemTraceManager Trace { get; }
    GemLegacyHandlers Legacy { get; }
    IGemTransport Transport { get; }
    GemStreamRouter Router { get; }

    Task StartAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);

    Task<bool> TriggerEventAsync(
        GemId ceid,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides = null,
        CancellationToken ct = default);

    Task<bool> SendAnnotatedEventAsync(
        GemId ceid,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides = null,
        CancellationToken ct = default);

    Task<bool> SetAlarmAsync(GemId alid, CancellationToken ct = default);
    Task<bool> ClearAlarmAsync(GemId alid, CancellationToken ct = default);

    Task<byte> SendTerminalRequestAsync(
        byte terminalId,
        string text,
        bool replyExpected = true,
        CancellationToken ct = default);

    Task<GemRecipeTransferResult> UploadRecipeToHostAsync(
        string ppid,
        bool sendInquire = true,
        CancellationToken ct = default);

    Task<GemRecipeDownloadResult> DownloadRecipeFromHostAsync(
        string ppid,
        bool saveToStore = true,
        CancellationToken ct = default);
}
