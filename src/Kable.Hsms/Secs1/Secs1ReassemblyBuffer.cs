namespace Kable.Hsms.Secs1;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Kable.Hsms.Protocol;

internal sealed class Secs1ReassemblyBuffer : IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<ulong, AssemblyEntry> _assemblies = [];
    private readonly TimeSpan _t4Timeout;
    private readonly int _maxMessageSize;
    private readonly TimeProvider _timeProvider;
    private readonly Action<Secs1ProtocolErrorKind, string, Secs1BlockHeader?> _onProtocolError;
    private bool _disposed;

    public Secs1ReassemblyBuffer(
        TimeSpan t4Timeout,
        int maxMessageSize,
        TimeProvider timeProvider,
        Action<Secs1ProtocolErrorKind, string, Secs1BlockHeader?> onProtocolError)
    {
        _t4Timeout = t4Timeout;
        _maxMessageSize = maxMessageSize;
        _timeProvider = timeProvider;
        _onProtocolError = onProtocolError;
    }

    public HsmsMessage? AddBlock(Secs1BlockHeader header, ReadOnlyMemory<byte> payload)
    {
        if (payload.Length > _maxMessageSize)
        {
            _onProtocolError(
                Secs1ProtocolErrorKind.PayloadLimitExceeded,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SECS-I block payload ({payload.Length} bytes) exceeds MaxMessageSize ({_maxMessageSize})."),
                header);
            return null;
        }

        ulong key = MakeKey(header.DeviceId, header.SystemBytes);
        AssemblyEntry? completed = null;
        AssemblyEntry? aborted = null;
        Secs1ProtocolErrorKind? errorKind = null;
        string? errorMessage = null;

        lock (_sync)
        {
            if (_disposed)
            {
                return null;
            }

            if (!_assemblies.TryGetValue(key, out var entry))
            {
                if (header.EBit)
                {
                    if (header.BlockNumber > 1)
                    {
                        errorKind = Secs1ProtocolErrorKind.BlockSequenceError;
                        errorMessage = string.Create(
                            CultureInfo.InvariantCulture,
                            $"SECS-I single-block message has invalid BlockNumber {header.BlockNumber} (expected 0 or 1).");
                    }
                    else
                    {
                        return new HsmsMessage(header.ToHsmsHeader(), payload);
                    }
                }
                else if (header.BlockNumber != 1)
                {
                    errorKind = Secs1ProtocolErrorKind.BlockSequenceError;
                    errorMessage = string.Create(
                        CultureInfo.InvariantCulture,
                        $"SECS-I multi-block first block has BlockNumber {header.BlockNumber} (expected 1).");
                }
                else
                {
                    var created = new AssemblyEntry(header, payload.Span);
                    if (_t4Timeout > TimeSpan.Zero)
                    {
                        created.Timer = _timeProvider.CreateTimer(
                            static state => ((T4TimeoutState)state!).Owner.OnT4Expired(((T4TimeoutState)state).Key),
                            new T4TimeoutState(this, key),
                            _t4Timeout,
                            Timeout.InfiniteTimeSpan);
                    }

                    _assemblies[key] = created;
                    return null;
                }
            }
            else
            {
                if (header.Stream != entry.FirstHeader.Stream || header.Function != entry.FirstHeader.Function)
                {
                    _assemblies.Remove(key);
                    aborted = entry;
                    errorKind = Secs1ProtocolErrorKind.BlockSequenceError;
                    errorMessage = string.Create(
                        CultureInfo.InvariantCulture,
                        $"SECS-I multi-block S{header.Stream}F{header.Function} mismatched ongoing S{entry.FirstHeader.Stream}F{entry.FirstHeader.Function}.");
                }
                else if (header.BlockNumber == entry.LastBlockNumber)
                {
                    // Duplicate retry block after lost ACK: ignore without corrupting buffer and refresh T4.
                    entry.Timer?.Change(_t4Timeout, Timeout.InfiniteTimeSpan);
                    return null;
                }
                else if (header.BlockNumber != (ushort)(entry.LastBlockNumber + 1))
                {
                    _assemblies.Remove(key);
                    aborted = entry;
                    errorKind = Secs1ProtocolErrorKind.BlockSequenceError;
                    errorMessage = string.Create(
                        CultureInfo.InvariantCulture,
                        $"SECS-I block sequence mismatch: expected {(ushort)(entry.LastBlockNumber + 1)}, received {header.BlockNumber}.");
                }
                else if (entry.Buffer.WrittenCount + payload.Length > _maxMessageSize)
                {
                    _assemblies.Remove(key);
                    aborted = entry;
                    errorKind = Secs1ProtocolErrorKind.PayloadLimitExceeded;
                    errorMessage = string.Create(
                        CultureInfo.InvariantCulture,
                        $"SECS-I reassembled payload exceeds MaxMessageSize ({_maxMessageSize} bytes).");
                }
                else
                {
                    if (!payload.IsEmpty)
                    {
                        entry.Buffer.Write(payload.Span);
                    }

                    entry.LastBlockNumber = header.BlockNumber;
                    if (header.EBit)
                    {
                        _assemblies.Remove(key);
                        completed = entry;
                    }
                    else
                    {
                        entry.Timer?.Change(_t4Timeout, Timeout.InfiniteTimeSpan);
                        return null;
                    }
                }
            }
        }

        aborted?.DisposeTimer();
        if (errorKind.HasValue && errorMessage is not null)
        {
            _onProtocolError(errorKind.Value, errorMessage, header);
            return null;
        }

        if (completed is not null)
        {
            completed.DisposeTimer();
            ReadOnlyMemory<byte> body = completed.Buffer.WrittenCount == 0
                ? ReadOnlyMemory<byte>.Empty
                : completed.Buffer.WrittenSpan.ToArray();
            return new HsmsMessage(completed.FirstHeader.ToHsmsHeader(), body);
        }

        return null;
    }

    public void Dispose()
    {
        List<AssemblyEntry> entries;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            entries = [.. _assemblies.Values];
            _assemblies.Clear();
        }

        for (int i = 0; i < entries.Count; i++)
        {
            entries[i].DisposeTimer();
        }
    }

    private void OnT4Expired(ulong key)
    {
        AssemblyEntry? expired;
        lock (_sync)
        {
            if (_disposed || !_assemblies.Remove(key, out expired))
            {
                return;
            }
        }

        expired.DisposeTimer();
        _onProtocolError(
            Secs1ProtocolErrorKind.T4InterBlockTimeout,
            string.Create(
                CultureInfo.InvariantCulture,
                $"SECS-I T4 inter-block timeout ({_t4Timeout.TotalMilliseconds:F0} ms) expired awaiting block {(ushort)(expired.LastBlockNumber + 1)}."),
            expired.FirstHeader);
    }

    private static ulong MakeKey(ushort deviceId, uint systemBytes)
        => ((ulong)deviceId << 32) | systemBytes;

    private sealed class AssemblyEntry
    {
        public Secs1BlockHeader FirstHeader { get; }
        public ArrayBufferWriter<byte> Buffer { get; } = new();
        public ushort LastBlockNumber { get; set; }
        public ITimer? Timer { get; set; }

        public AssemblyEntry(Secs1BlockHeader firstHeader, ReadOnlySpan<byte> firstPayload)
        {
            FirstHeader = firstHeader;
            LastBlockNumber = firstHeader.BlockNumber;
            if (!firstPayload.IsEmpty)
            {
                Buffer.Write(firstPayload);
            }
        }

        public void DisposeTimer()
        {
            Timer?.Dispose();
            Timer = null;
        }
    }

    private sealed record T4TimeoutState(Secs1ReassemblyBuffer Owner, ulong Key);
}
