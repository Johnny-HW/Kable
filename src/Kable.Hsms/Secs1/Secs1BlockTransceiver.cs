namespace Kable.Hsms.Secs1;

using System;
using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Exceptions;
using Kable.Hsms.Protocol;

internal sealed class Secs1BlockTransceiver
{
    private readonly IConnectionContext _connection;
    private readonly Secs1Options _options;
    private readonly TimeProvider _timeProvider;
    private readonly Secs1WireReader _wireReader;
    private readonly Secs1ReassemblyBuffer _reassembly;
    private readonly Action<HsmsMessage> _onMessageReceived;
    private readonly Action<Secs1ProtocolErrorKind, string, Secs1BlockHeader?> _onProtocolError;
    private readonly ArrayBufferWriter<byte> _txWriter = new(300);
    private readonly byte[] _rxBlockBuffer = new byte[1 + Secs1BlockCodec.MaxBlockLength + Secs1BlockCodec.ChecksumSize];

    public Secs1BlockTransceiver(
        IConnectionContext connection,
        Secs1Options options,
        TimeProvider timeProvider,
        Secs1WireReader wireReader,
        Secs1ReassemblyBuffer reassembly,
        Action<HsmsMessage> onMessageReceived,
        Action<Secs1ProtocolErrorKind, string, Secs1BlockHeader?> onProtocolError)
    {
        _connection = connection;
        _options = options;
        _timeProvider = timeProvider;
        _wireReader = wireReader;
        _reassembly = reassembly;
        _onMessageReceived = onMessageReceived;
        _onProtocolError = onProtocolError;
    }

    public async ValueTask SendBlockWithRetryAsync(
        Secs1Block block,
        CancellationToken workCt,
        CancellationToken loopCt)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(loopCt, workCt);
        CancellationToken ct = linked.Token;
        int retries = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await SendControlByteAsync(Secs1BlockCodec.Enq, ct).ConfigureAwait(false);

            BidWaitResult bid = await WaitForEotOrContentionAsync(ct).ConfigureAwait(false);
            if (bid == BidWaitResult.Eof)
            {
                throw new DeviceDisconnectedException("SECS-I link closed while waiting for EOT.");
            }

            if (bid == BidWaitResult.ContentionYield)
            {
                // Master yields to Equipment: send EOT, receive Equipment's block, then re-bid without consuming a retry.
                await SendControlByteAsync(Secs1BlockCodec.Eot, ct).ConfigureAwait(false);
                if (!await ReceiveBlockAsync(ct).ConfigureAwait(false))
                {
                    throw new DeviceDisconnectedException("SECS-I link closed while receiving contended block.");
                }

                continue;
            }

            if (bid == BidWaitResult.EotReceived)
            {
                await SendEncodedBlockAsync(block, ct).ConfigureAwait(false);

                var (ackStatus, ackByte) = await _wireReader.ReadByteAsync(_options.T2ProtocolTimeout, ct).ConfigureAwait(false);
                if (ackStatus == Secs1ReadStatus.Eof)
                {
                    throw new DeviceDisconnectedException("SECS-I link closed while waiting for ACK.");
                }

                if (ackStatus == Secs1ReadStatus.Ok && ackByte == Secs1BlockCodec.Ack)
                {
                    return;
                }

                if (ackStatus == Secs1ReadStatus.Timeout)
                {
                    _onProtocolError(
                        Secs1ProtocolErrorKind.T2ProtocolTimeout,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"SECS-I T2 timeout ({_options.T2ProtocolTimeout.TotalMilliseconds:F0} ms) awaiting ACK/NAK."),
                        block.Header);
                }
            }
            else if (bid == BidWaitResult.Timeout)
            {
                _onProtocolError(
                    Secs1ProtocolErrorKind.T2ProtocolTimeout,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"SECS-I T2 timeout ({_options.T2ProtocolTimeout.TotalMilliseconds:F0} ms) awaiting EOT."),
                    block.Header);
            }

            retries++;
            if (retries > _options.RetryLimit)
            {
                string message = string.Create(
                    CultureInfo.InvariantCulture,
                    $"SECS-I block {block.Header.BlockNumber} exceeded RetryLimit ({_options.RetryLimit}).");
                _onProtocolError(Secs1ProtocolErrorKind.RetryLimitExceeded, message, block.Header);
                throw new Secs1Exception(message, Secs1ProtocolErrorKind.RetryLimitExceeded);
            }
        }
    }

    public async ValueTask<bool> ReceiveBlockAsync(CancellationToken ct)
    {
        var (lenStatus, lengthByte) = await _wireReader.ReadByteAsync(_options.T2ProtocolTimeout, ct).ConfigureAwait(false);
        if (lenStatus == Secs1ReadStatus.Eof)
        {
            return false;
        }

        if (lenStatus == Secs1ReadStatus.Timeout)
        {
            _onProtocolError(
                Secs1ProtocolErrorKind.T2ProtocolTimeout,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SECS-I T2 timeout ({_options.T2ProtocolTimeout.TotalMilliseconds:F0} ms) awaiting block length byte."),
                null);
            return true;
        }

        if (lengthByte < Secs1BlockCodec.MinBlockLength || lengthByte > Secs1BlockCodec.MaxBlockLength)
        {
            _onProtocolError(
                Secs1ProtocolErrorKind.InvalidBlockLength,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SECS-I received invalid block length byte 0x{lengthByte:X2}."),
                null);
            await _wireReader.DrainUntilQuietAsync(_options.T1InterCharacterTimeout, ct).ConfigureAwait(false);
            await SendControlByteAsync(Secs1BlockCodec.Nak, ct).ConfigureAwait(false);
            return true;
        }

        _rxBlockBuffer[0] = lengthByte;
        int remainingCount = lengthByte + Secs1BlockCodec.ChecksumSize;
        Secs1ReadStatus bodyStatus = await _wireReader.ReadExactWithT1Async(
            _rxBlockBuffer,
            offset: 1,
            remainingCount,
            _options.T1InterCharacterTimeout,
            ct).ConfigureAwait(false);

        if (bodyStatus == Secs1ReadStatus.Eof)
        {
            return false;
        }

        if (bodyStatus == Secs1ReadStatus.Timeout)
        {
            _onProtocolError(
                Secs1ProtocolErrorKind.T1InterCharacterTimeout,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SECS-I T1 inter-character timeout ({_options.T1InterCharacterTimeout.TotalMilliseconds:F0} ms) expired mid-block."),
                null);
            await SendControlByteAsync(Secs1BlockCodec.Nak, ct).ConfigureAwait(false);
            return true;
        }

        var decodeStatus = Secs1BlockCodec.TryDecodeBlock(
            _rxBlockBuffer.AsSpan(0, 1 + remainingCount),
            out var header,
            out var payload,
            out _);

        if (decodeStatus != Secs1BlockDecodeStatus.Decoded)
        {
            _onProtocolError(
                Secs1ProtocolErrorKind.ChecksumMismatch,
                string.Create(CultureInfo.InvariantCulture, $"SECS-I block decode failed ({decodeStatus})."),
                null);
            await SendControlByteAsync(Secs1BlockCodec.Nak, ct).ConfigureAwait(false);
            return true;
        }

        await SendControlByteAsync(Secs1BlockCodec.Ack, ct).ConfigureAwait(false);

        HsmsMessage? completeMessage = _reassembly.AddBlock(header, payload);
        if (completeMessage is not null)
        {
            _onMessageReceived(completeMessage);
        }

        return true;
    }

    public async ValueTask SendControlByteAsync(byte controlByte, CancellationToken ct)
    {
        Span<byte> span = _connection.Output.GetSpan(1);
        span[0] = controlByte;
        _connection.Output.Advance(1);
        await _connection.Output.FlushAsync(ct).ConfigureAwait(false);
    }

    private async ValueTask<BidWaitResult> WaitForEotOrContentionAsync(CancellationToken ct)
    {
        TimeSpan t2 = _options.T2ProtocolTimeout;
        long start = _timeProvider.GetTimestamp();

        while (true)
        {
            TimeSpan remaining = t2 <= TimeSpan.Zero
                ? TimeSpan.Zero
                : t2 - _timeProvider.GetElapsedTime(start);
            if (t2 > TimeSpan.Zero && remaining <= TimeSpan.Zero)
            {
                return BidWaitResult.Timeout;
            }

            var (status, value) = await _wireReader.ReadByteAsync(remaining, ct).ConfigureAwait(false);
            if (status == Secs1ReadStatus.Eof)
            {
                return BidWaitResult.Eof;
            }

            if (status == Secs1ReadStatus.Timeout)
            {
                return BidWaitResult.Timeout;
            }

            if (value == Secs1BlockCodec.Eot)
            {
                return BidWaitResult.EotReceived;
            }

            if (value == Secs1BlockCodec.Enq)
            {
                if (_options.IsMaster)
                {
                    return BidWaitResult.ContentionYield;
                }

                // Equipment (Slave) wins contention and continues waiting for Host's EOT.
                continue;
            }

            return BidWaitResult.UnexpectedByte;
        }
    }

    private async ValueTask SendEncodedBlockAsync(Secs1Block block, CancellationToken ct)
    {
        _txWriter.Clear();
        Secs1BlockCodec.EncodeBlock(block.Header, block.Payload.Span, _txWriter);
        _connection.Output.Write(_txWriter.WrittenSpan);
        await _connection.Output.FlushAsync(ct).ConfigureAwait(false);
    }

    private enum BidWaitResult
    {
        EotReceived = 0,
        ContentionYield = 1,
        Timeout = 2,
        UnexpectedByte = 3,
        Eof = 4
    }
}
