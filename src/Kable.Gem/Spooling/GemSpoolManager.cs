namespace Kable.Gem.Spooling;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.States;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Logging;

/// <summary>
/// SEMI E30 message spooling manager supporting S2F43/44 stream/function filtering and S6F23/24 transmit/purge.
/// </summary>
[SuppressMessage(
    "IDisposableAnalyzers.Correctness",
    "IDISP006:Implement IDisposable",
    Justification = "GemSpoolManager implements IAsyncDisposable and releases managed transmitter asynchronously.")]
public sealed class GemSpoolManager : IAsyncDisposable
{
    public const byte RspackOk = GemSpoolFilter.RspackOk;
    public const byte RspackRejected = GemSpoolFilter.RspackRejected;
    public const byte StrackSpoolNotAllowed = GemSpoolFilter.StrackSpoolNotAllowed;
    public const byte StrackSecondaryFunction = GemSpoolFilter.StrackSecondaryFunction;
    public const byte RsdaOk = 0;
    public const byte RsdaBusy = 1;
    public const byte RsdaEmpty = 2;

    private readonly IGemSpoolStore _store;
    private readonly GemStateMachine _stateMachine;
    private readonly GemOptions _options;
    private readonly Func<GemSpoolRecord, CancellationToken, Task<bool>>? _transmitHandler;
    private readonly GemSpoolFilter _filter = new();
    private readonly GemSpoolTransmitter _transmitter;

    public GemSpoolManager(
        IGemSpoolStore store,
        GemStateMachine stateMachine,
        GemOptions? options = null,
        Func<GemSpoolRecord, CancellationToken, Task<bool>>? transmitHandler = null,
        ILogger? logger = null,
        Action<Exception>? onTransmitError = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _stateMachine = stateMachine ?? throw new ArgumentNullException(nameof(stateMachine));
        _options = options ?? new GemOptions();
        _transmitHandler = transmitHandler;
        _transmitter = new GemSpoolTransmitter(_store, _stateMachine, logger, onTransmitError);
    }

    public Task ActiveTransmitTask => _transmitter.ActiveTransmitTask;

    public Task WaitForTransmitIdleAsync(CancellationToken ct = default)
        => _transmitter.WaitForIdleAsync(ct);

    public void CancelActiveTransmit() => _transmitter.CancelActive();

    public async Task<GemSpoolStats> InitializeAsync(CancellationToken ct = default)
    {
        GemSpoolStats stats = await _store.GetStatsAsync(ct).ConfigureAwait(false);
        _stateMachine.SetSpoolState(
            stats.Count > 0 ? GemSpoolState.Active : GemSpoolState.Inactive,
            stats.Count > 0 ? "PersistedSpoolDetected" : "SpoolEmpty");
        return stats;
    }

    public bool ShouldSpool(byte stream, byte function) => _filter.ShouldSpool(stream, function);

    public SecsItem HandleS2F43(SecsItem? requestBody) => _filter.HandleS2F43(requestBody);

    public Task<SecsItem?> HandleS2F43Async(HsmsMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<SecsItem?>(_filter.HandleS2F43(message.DecodeBody()));
    }

    public async Task<bool> EnqueueSpoolMessageAsync(
        byte stream,
        byte function,
        ReadOnlyMemory<byte> body,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        if (!ShouldSpool(stream, function))
        {
            return false;
        }

        bool enqueued = await _store.EnqueueAsync(stream, function, body, replyExpected, ct).ConfigureAwait(false);
        if (enqueued && _stateMachine.SpoolState == GemSpoolState.Inactive)
        {
            _stateMachine.SetSpoolState(GemSpoolState.Active, "MessageSpooled");
        }

        return enqueued;
    }

    public Task<bool> EnqueueSpoolMessageAsync(
        byte stream,
        byte function,
        SecsItem? body,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ReadOnlyMemory<byte> encoded = body is null ? ReadOnlyMemory<byte>.Empty : Secs2Encoder.Encode(body);
        return EnqueueSpoolMessageAsync(stream, function, encoded, replyExpected, ct);
    }

    public async Task<int> TransmitSpoolAsync(
        Func<GemSpoolRecord, CancellationToken, Task<bool>> sender,
        uint maxTransmit = 0,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sender);
        _transmitter.ThrowIfDisposed();
        if (!_transmitter.TryAcquireBusy())
        {
            throw new InvalidOperationException("A spool transmit or purge operation is already in progress.");
        }

        try
        {
            return await _transmitter.TransmitCoreAsync(sender, maxTransmit, ct).ConfigureAwait(false);
        }
        finally
        {
            _transmitter.ReleaseBusy();
        }
    }

    public async Task PurgeSpoolAsync(CancellationToken ct = default)
    {
        _transmitter.ThrowIfDisposed();
        if (!_transmitter.TryAcquireBusy())
        {
            throw new InvalidOperationException("A spool transmit or purge operation is already in progress.");
        }

        try
        {
            await _transmitter.PurgeCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _transmitter.ReleaseBusy();
        }
    }

    public Task<SecsItem> HandleS6F23Async(SecsItem? requestBody, CancellationToken ct = default)
        => HandleS6F23Async(requestBody, _transmitHandler, ct);

    public async Task<SecsItem> HandleS6F23Async(
        SecsItem? requestBody,
        Func<GemSpoolRecord, CancellationToken, Task<bool>>? sender,
        CancellationToken ct = default)
    {
        _transmitter.ThrowIfDisposed();
        byte rsdc = GemSpoolFilter.ReadU1OrBinaryByte(requestBody, "RSDC");
        if (rsdc > 1)
        {
            throw new FormatException($"Unsupported S6F23 RSDC value: {rsdc}.");
        }

        if (!_transmitter.TryAcquireBusy())
        {
            return SecsItem.B(RsdaBusy);
        }

        bool ownershipTransferred = false;
        try
        {
            GemSpoolStats stats = await _store.GetStatsAsync(ct).ConfigureAwait(false);
            if (stats.Count == 0)
            {
                _stateMachine.SetSpoolState(GemSpoolState.Inactive, "SpoolEmpty");
                return SecsItem.B(RsdaEmpty);
            }

            if (rsdc == 1)
            {
                await _transmitter.PurgeCoreAsync(ct).ConfigureAwait(false);
                return SecsItem.B(RsdaOk);
            }

            _stateMachine.SetSpoolState(GemSpoolState.Transmit, "S6F23");
            if (sender is not null)
            {
                uint maxTx = _options.MaxSpoolTransmit > 0 ? (uint)_options.MaxSpoolTransmit : 0u;
                _transmitter.StartBackground(sender, maxTx);
                ownershipTransferred = true;
            }

            return SecsItem.B(RsdaOk);
        }
        finally
        {
            if (!ownershipTransferred)
            {
                _transmitter.ReleaseBusy();
            }
        }
    }

    public async Task<SecsItem?> HandleS6F23Async(HsmsMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        return await HandleS6F23Async(message.DecodeBody(), ct).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => _transmitter.DisposeAsync();
}
