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
using Kable.Gem.Diagnostics;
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
    private readonly GemTraceHandlers _traceHandlers;
    private readonly GemDiagnosticHandlers _diagnosticHandlers;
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
        _options.Validate();

        _spoolStore = spoolStore ?? CreateDefaultSpoolStore(_options);

        Roles = new GemRoleBindingMap();
        State = new GemStateMachine(_options);
        Clock = new GemClockService(_options);
        Variables = new GemVariableRegistry(_options, State, Clock, roles: Roles);
        Events = new GemEventManager(Variables, _options.Dialect);
        Alarms = new GemAlarmManager(_options.Dialect);
        Commands = new GemRemoteCommandRouter();
        Spooling = new GemSpoolManager(_spoolStore, State, _options, TransmitSpoolRecordAsync, _logger);
        Recipes = new GemRecipeManager(recipeStore ?? new InMemoryGemRecipeStore(), _options);
        Terminal = new GemTerminalManager();
        Limits = new GemLimitsManager(
            vid => Variables.TryGetDefinition(
                GemIdCodec.Resolve(vid, _options.Dialect.IdFormat, candidate => Variables.TryGetDefinition(candidate, out _)),
                out _),
            dialect: _options.Dialect);
        Router = new GemStreamRouter(
            validateDeviceId: _options.Dialect.StrictDeviceIdValidation,
            logger: routerLogger)
        {
            ExpectedDeviceId = _options.DeviceId > 0 ? _options.DeviceId : _transport.DeviceId
        };

        _variableHandlers = new GemVariableHandlers(Variables, _options.Dialect);
        _eventHandlers = new GemEventHandlers(Events);
        Trace = new GemTraceManager(Variables, Clock, SendOrSpoolAsync, _options.Dialect, _timeProvider, _logger);
        _traceHandlers = new GemTraceHandlers(Trace);
        _diagnosticHandlers = new GemDiagnosticHandlers(_options);
        Legacy = new GemLegacyHandlers(SendOrSpoolAsync, () => _options.Dialect);

        WireLiveStatusVariables();
        RegisterHandlers();
    }

    public GemOptions Options => _options;
    public GemRoleBindingMap Roles { get; }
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
    public GemTraceManager Trace { get; }
    public GemLegacyHandlers Legacy { get; }
    public GemDiagnosticHandlers Diagnostics => _diagnosticHandlers;
    public IGemTransport Transport => _transport;
    public GemStreamRouter Router { get; }

    public Task<bool> TriggerEventAsync(
        GemId ceid,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides = null,
        CancellationToken ct = default)
        => TriggerEventCoreAsync(ceid, function: 11, annotated: false, dvidOverrides, ct);

    public Task<bool> SendAnnotatedEventAsync(
        GemId ceid,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides = null,
        CancellationToken ct = default)
        => TriggerEventCoreAsync(ceid, function: 13, annotated: true, dvidOverrides, ct);

    private async Task<bool> TriggerEventCoreAsync(
        GemId ceid,
        byte function,
        bool annotated,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides,
        CancellationToken ct)
    {
        ThrowIfDisposed();
        if (!Events.IsEventEnabled(ceid))
        {
            return false;
        }

        SecsItem body = annotated
            ? Events.BuildAnnotatedEventReportBody(ceid, dvidOverrides)
            : Events.BuildEventReportBody(ceid, dvidOverrides);
        return await SendOrSpoolAsync(
            stream: 6,
            function: function,
            body,
            replyExpected: _options.Dialect.S6F11RequireReply,
            ct).ConfigureAwait(false);
    }

    public async Task<bool> SetAlarmAsync(GemId alid, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return await TransitionAlarmAsync(alid, targetSet: true, ct).ConfigureAwait(false);
    }

    public async Task<bool> ClearAlarmAsync(GemId alid, CancellationToken ct = default)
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

    public Task<GemRecipeTransferResult> UploadRecipeToHostAsync(
        string ppid,
        bool sendInquire = true,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return Recipes.UploadRecipeToHostAsync(_transport, ppid, sendInquire, ct);
    }

    public Task<GemRecipeDownloadResult> DownloadRecipeFromHostAsync(
        string ppid,
        bool saveToStore = true,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return Recipes.DownloadRecipeFromHostAsync(_transport, ppid, saveToStore, ct);
    }

    private async Task<bool> TransitionAlarmAsync(GemId alid, bool targetSet, CancellationToken ct)
    {
        if (!Alarms.TryTransitionAlarm(alid, targetSet, out GemAlarmDefinition def, out bool isEnabled))
        {
            return false;
        }

        if (isEnabled)
        {
            SecsItem body = GemAlarmManager.BuildS5F1Body(def, targetSet, _options.Dialect.IdFormat);
            _ = await SendOrSpoolAsync(stream: 5, function: 1, body, replyExpected: true, ct).ConfigureAwait(false);
        }

        GemId? ceid = targetSet ? def.SetEventId : def.ClearEventId;
        if (ceid.HasValue)
        {
            _ = await TriggerEventAsync(ceid.Value, dvidOverrides: null, ct).ConfigureAwait(false);
        }

        return true;
    }

    private void WireLiveStatusVariables()
    {
        if (Roles.TryGetId(GemSemanticRoles.EventsEnabled, out GemId eventsEnabledId))
        {
            Variables.RegisterSvid(
                eventsEnabledId,
                "EventsEnabled",
                SecsItemFormat.List,
                () => BuildIdList(Events.GetEnabledEventIds()));
        }

        if (Roles.TryGetId(GemSemanticRoles.AlarmsEnabled, out GemId alarmsEnabledId))
        {
            Variables.RegisterSvid(
                alarmsEnabledId,
                "AlarmsEnabled",
                SecsItemFormat.List,
                () => BuildIdList(Alarms.GetEnabledAlarmIds()));
        }

        if (Roles.TryGetId(GemSemanticRoles.AlarmsSet, out GemId alarmsSetId))
        {
            Variables.RegisterSvid(
                alarmsSetId,
                "AlarmsSet",
                SecsItemFormat.List,
                () => BuildIdList(Alarms.GetSetAlarmIds()));
        }
    }

    private SecsItem BuildIdList(IReadOnlyList<GemId> ids)
    {
        if (ids.Count == 0)
        {
            return SecsItem.L();
        }

        SecsItem[] items = new SecsItem[ids.Count];
        for (int i = 0; i < ids.Count; i++)
        {
            items[i] = GemIdCodec.Encode(ids[i], _options.Dialect.IdFormat);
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
