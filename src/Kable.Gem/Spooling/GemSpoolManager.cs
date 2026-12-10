namespace Kable.Gem.Spooling;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.States;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

/// <summary>
/// SEMI E30 message spooling manager supporting S2F43/44 stream/function filtering and S6F23/24 transmit/purge.
/// </summary>
public sealed class GemSpoolManager
{
    public const byte RspackOk = GemSpoolFilter.RspackOk;
    public const byte RspackRejected = GemSpoolFilter.RspackRejected;
    public const byte StrackSpoolNotAllowed = GemSpoolFilter.StrackSpoolNotAllowed;
    public const byte StrackSecondaryFunction = GemSpoolFilter.StrackSecondaryFunction;
    public const byte RsdaOk = 0;
    public const byte RsdaBusy = 1;
    public const byte RsdaEmpty = 2;

    private const int DefaultPeekBatchSize = 64;

    private readonly IGemSpoolStore _store;
    private readonly GemStateMachine _stateMachine;
    private readonly GemOptions _options;
    private readonly Func<GemSpoolRecord, CancellationToken, Task<bool>>? _transmitHandler;
    private readonly GemSpoolFilter _filter = new();
    private int _transferBusy;

    public GemSpoolManager(
        IGemSpoolStore store,
        GemStateMachine stateMachine,
        GemOptions? options = null,
        Func<GemSpoolRecord, CancellationToken, Task<bool>>? transmitHandler = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _stateMachine = stateMachine ?? throw new ArgumentNullException(nameof(stateMachine));
        _options = options ?? new GemOptions();
        _transmitHandler = transmitHandler;
    }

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
        if (Interlocked.CompareExchange(ref _transferBusy, 1, 0) != 0)
        {
            throw new InvalidOperationException("A spool transmit or purge operation is already in progress.");
        }

        int transmitted = 0;
        try
        {
            GemSpoolStats initial = await _store.GetStatsAsync(ct).ConfigureAwait(false);
            if (initial.Count == 0)
            {
                _stateMachine.SetSpoolState(GemSpoolState.Inactive, "SpoolEmpty");
                return 0;
            }

            _stateMachine.SetSpoolState(GemSpoolState.Transmit, "TransmitSpool");

            while (maxTransmit == 0 || transmitted < maxTransmit)
            {
                int batchLimit = maxTransmit == 0
                    ? DefaultPeekBatchSize
                    : (int)Math.Min((uint)DefaultPeekBatchSize, maxTransmit - (uint)transmitted);

                IReadOnlyList<GemSpoolRecord> batch = await _store.PeekBatchAsync(batchLimit, ct).ConfigureAwait(false);
                if (batch.Count == 0)
                {
                    break;
                }

                long lastSentId = 0;
                bool stopped = false;
                for (int i = 0; i < batch.Count; i++)
                {
                    GemSpoolRecord record = batch[i];
                    if (!await sender(record, ct).ConfigureAwait(false))
                    {
                        stopped = true;
                        break;
                    }

                    lastSentId = record.SequenceId;
                    transmitted++;
                }

                if (lastSentId > 0)
                {
                    await _store.DeleteUpToAsync(lastSentId, ct).ConfigureAwait(false);
                }

                if (stopped)
                {
                    break;
                }
            }

            GemSpoolStats remaining = await _store.GetStatsAsync(ct).ConfigureAwait(false);
            _stateMachine.SetSpoolState(
                remaining.Count == 0 ? GemSpoolState.Inactive : GemSpoolState.Active,
                remaining.Count == 0 ? "SpoolTransmitted" : "SpoolTransmitPartial");
            return transmitted;
        }
        catch
        {
            if (_stateMachine.SpoolState == GemSpoolState.Transmit)
            {
                _stateMachine.SetSpoolState(GemSpoolState.Active, "SpoolTransmitInterrupted");
            }

            throw;
        }
        finally
        {
            Interlocked.Exchange(ref _transferBusy, 0);
        }
    }

    public async Task PurgeSpoolAsync(CancellationToken ct = default)
    {
        if (Interlocked.CompareExchange(ref _transferBusy, 1, 0) != 0)
        {
            throw new InvalidOperationException("A spool transmit or purge operation is already in progress.");
        }

        try
        {
            _stateMachine.SetSpoolState(GemSpoolState.Purge, "PurgeSpool");
            await _store.PurgeAsync(ct).ConfigureAwait(false);
            _stateMachine.SetSpoolState(GemSpoolState.Inactive, "SpoolPurged");
        }
        finally
        {
            Interlocked.Exchange(ref _transferBusy, 0);
        }
    }

    public Task<SecsItem> HandleS6F23Async(SecsItem? requestBody, CancellationToken ct = default)
        => HandleS6F23Async(requestBody, _transmitHandler, ct);

    public async Task<SecsItem> HandleS6F23Async(
        SecsItem? requestBody,
        Func<GemSpoolRecord, CancellationToken, Task<bool>>? sender,
        CancellationToken ct = default)
    {
        byte rsdc = GemSpoolFilter.ReadU1OrBinaryByte(requestBody, "RSDC");
        if (rsdc > 1)
        {
            throw new FormatException($"Unsupported S6F23 RSDC value: {rsdc}.");
        }

        if (Volatile.Read(ref _transferBusy) != 0)
        {
            return SecsItem.B(RsdaBusy);
        }

        GemSpoolStats stats = await _store.GetStatsAsync(ct).ConfigureAwait(false);
        if (stats.Count == 0)
        {
            _stateMachine.SetSpoolState(GemSpoolState.Inactive, "SpoolEmpty");
            return SecsItem.B(RsdaEmpty);
        }

        if (rsdc == 1)
        {
            await PurgeSpoolAsync(ct).ConfigureAwait(false);
            return SecsItem.B(RsdaOk);
        }

        if (sender != null)
        {
            uint maxTx = _options.MaxSpoolTransmit > 0 ? (uint)_options.MaxSpoolTransmit : 0u;
            await TransmitSpoolAsync(sender, maxTx, ct).ConfigureAwait(false);
        }
        else
        {
            _stateMachine.SetSpoolState(GemSpoolState.Transmit, "S6F23");
        }

        return SecsItem.B(RsdaOk);
    }

    public async Task<SecsItem?> HandleS6F23Async(HsmsMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        return await HandleS6F23Async(message.DecodeBody(), ct).ConfigureAwait(false);
    }
}
