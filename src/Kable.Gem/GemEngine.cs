namespace Kable.Gem;

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Alarms;
using Kable.Gem.Commands;
using Kable.Gem.Data;
using Kable.Gem.Events;
using Kable.Gem.Limits;
using Kable.Gem.Models;
using Kable.Gem.Recipes;
using Kable.Gem.Routing;
using Kable.Gem.Spooling;
using Kable.Gem.States;
using Kable.Gem.Terminal;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// Full SEMI E30 GEM equipment engine wiring state machines, variables, events, alarms, spooling, recipes, terminal, and limits.
/// </summary>
[SuppressMessage(
    "IDisposableAnalyzers.Correctness",
    "IDISP006:Implement IDisposable",
    Justification = "GemEngine implements IAsyncDisposable and releases managed CTS and stores asynchronously.")]
public sealed partial class GemEngine : IGemEngine
{
    private readonly GemOptions _options;
    private readonly IGemTransport _transport;
    private readonly IGemSpoolStore _spoolStore;
    private readonly bool _ownsTransport;
    private readonly bool _ownsSpoolStore;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<GemEngine>? _logger;
    private readonly GemVariableHandlers _variableHandlers;
    private readonly GemEventHandlers _eventHandlers;
    private readonly object _lifecycleSync = new();

    private CancellationTokenSource? _lifetimeCts;
    private CancellationTokenSource? _establishCommCts;
    private Task? _establishCommTask;
    private IDisposable? _routerAttachment;
    private bool _started;
    private int _disposed;

    public GemEngine(
        IGemTransport transport,
        IOptions<GemOptions> options,
        IGemSpoolStore? spoolStore = null,
        IGemRecipeStore? recipeStore = null,
        bool ownsTransport = false,
        ILogger<GemEngine>? logger = null,
        ILogger<GemStreamRouter>? routerLogger = null)
        : this(
            transport,
            (options ?? throw new ArgumentNullException(nameof(options))).Value,
            spoolStore,
            recipeStore,
            ownsTransport,
            logger,
            routerLogger)
    {
    }

    public GemEngine(
        IGemTransport transport,
        GemOptions? options = null,
        IGemSpoolStore? spoolStore = null,
        IGemRecipeStore? recipeStore = null,
        bool ownsTransport = false,
        ILogger<GemEngine>? logger = null,
        ILogger<GemStreamRouter>? routerLogger = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _options = options ?? new GemOptions();
        _ownsTransport = ownsTransport;
        _ownsSpoolStore = spoolStore is null;
        _timeProvider = _options.TimeProvider ?? TimeProvider.System;
        _logger = logger;

        _spoolStore = spoolStore ?? CreateDefaultSpoolStore(_options);
        IGemRecipeStore resolvedRecipeStore = recipeStore ?? new InMemoryGemRecipeStore();

        State = new GemStateMachine(_options);
        Clock = new GemClockService(_options);
        Variables = new GemVariableRegistry(_options, State, Clock);
        Events = new GemEventManager(Variables);
        Alarms = new GemAlarmManager();
        Commands = new GemRemoteCommandRouter();
        Spooling = new GemSpoolManager(_spoolStore, State, _options, TransmitSpoolRecordAsync);
        Recipes = new GemRecipeManager(resolvedRecipeStore, _options);
        Terminal = new GemTerminalManager();
        Limits = new GemLimitsManager(vid => Variables.TryGetDefinition(vid, out _));
        Router = new GemStreamRouter(
            _options.DeviceId > 0 ? _options.DeviceId : _transport.DeviceId,
            logger: routerLogger);

        _variableHandlers = new GemVariableHandlers(Variables);
        _eventHandlers = new GemEventHandlers(Events);

        WireLiveStatusVariables();
        RegisterHandlers();
    }

    public GemStateMachine State { get; }
    public GemVariableRegistry Variables { get; }
    public GemEventManager Events { get; }
    public GemAlarmManager Alarms { get; }
    public GemRemoteCommandRouter Commands { get; }
    public GemSpoolManager Spooling { get; }
    public GemRecipeManager Recipes { get; }
    public GemTerminalManager Terminal { get; }
    public GemLimitsManager Limits { get; }
    public GemClockService Clock { get; }
    public IGemTransport Transport => _transport;
    public GemStreamRouter Router { get; }

    public async Task<bool> TriggerEventAsync(
        uint ceid,
        IReadOnlyDictionary<uint, SecsItem>? dvidOverrides = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (!Events.IsEventEnabled(ceid))
        {
            return false;
        }

        SecsItem body = Events.BuildEventReportBody(ceid, dvidOverrides);
        return await SendOrSpoolAsync(stream: 6, function: 11, body, replyExpected: true, ct).ConfigureAwait(false);
    }

    public async Task<bool> SetAlarmAsync(uint alid, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return await TransitionAlarmAsync(alid, targetSet: true, ct).ConfigureAwait(false);
    }

    public async Task<bool> ClearAlarmAsync(uint alid, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return await TransitionAlarmAsync(alid, targetSet: false, ct).ConfigureAwait(false);
    }

    public Task<byte> SendTerminalRequestAsync(
        byte terminalId,
        string text,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return Terminal.SendTerminalRequestAsync(_transport, terminalId, text, replyExpected, ct);
    }

    private async Task<bool> TransitionAlarmAsync(uint alid, bool targetSet, CancellationToken ct)
    {
        if (!Alarms.TryTransitionAlarm(alid, targetSet, out GemAlarmDefinition def, out bool isEnabled))
        {
            return false;
        }

        if (isEnabled)
        {
            SecsItem body = GemAlarmManager.BuildS5F1Body(def, targetSet);
            _ = await SendOrSpoolAsync(stream: 5, function: 1, body, replyExpected: true, ct).ConfigureAwait(false);
        }

        uint? ceid = targetSet ? def.SetEventId : def.ClearEventId;
        if (ceid.HasValue)
        {
            _ = await TriggerEventAsync(ceid.Value, dvidOverrides: null, ct).ConfigureAwait(false);
        }

        return true;
    }

    private void WireLiveStatusVariables()
    {
        Variables.RegisterSvid(
            GemVariableRegistry.EventsEnabledSvid,
            "EventsEnabled",
            SecsItemFormat.List,
            () => BuildU4List(Events.GetEnabledEventIds()));
        Variables.RegisterSvid(
            GemVariableRegistry.AlarmsEnabledSvid,
            "AlarmsEnabled",
            SecsItemFormat.List,
            () => BuildU4List(Alarms.GetEnabledAlarmIds()));
        Variables.RegisterSvid(
            GemVariableRegistry.AlarmsSetSvid,
            "AlarmsSet",
            SecsItemFormat.List,
            () => BuildU4List(Alarms.GetSetAlarmIds()));
    }

    private static SecsItem BuildU4List(IReadOnlyList<uint> ids)
    {
        if (ids.Count == 0)
        {
            return SecsItem.L();
        }

        SecsItem[] items = new SecsItem[ids.Count];
        for (int i = 0; i < ids.Count; i++)
        {
            items[i] = SecsItem.U4(ids[i]);
        }

        return SecsItem.L(items);
    }

    private static IGemSpoolStore CreateDefaultSpoolStore(GemOptions options)
        => string.IsNullOrWhiteSpace(options.SpoolDatabasePath)
            ? new InMemoryGemSpoolStore(options)
            : new SqliteGemSpoolStore(options);

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}
