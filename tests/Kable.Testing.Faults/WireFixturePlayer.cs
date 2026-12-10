namespace Kable.Testing.Faults;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

public sealed record WireExchange(
    ReadOnlyMemory<byte> ExpectedRequest,
    ReadOnlyMemory<byte> ResponsePayload,
    TimeSpan? Delay = null);

public sealed record WireReplayResult(
    int ExchangesCompleted,
    long BytesReceived,
    long BytesSent);

public sealed class WireFixturePlayer
{
    private readonly List<WireExchange> _exchanges = [];
    private readonly TimeProvider _timeProvider;

    public WireFixturePlayer(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public IReadOnlyList<WireExchange> Exchanges => _exchanges;

    public WireFixturePlayer AddExchange(
        string expectedRequestHex,
        string responseHex,
        TimeSpan? delay = null)
    {
        byte[] expected = ParseHex(expectedRequestHex);
        byte[] response = ParseHex(responseHex);
        return AddExchange(expected, response, delay);
    }

    public WireFixturePlayer AddExchange(
        ReadOnlyMemory<byte> expectedRequest,
        ReadOnlyMemory<byte> response,
        TimeSpan? delay = null)
    {
        if (expectedRequest.IsEmpty)
        {
            throw new ArgumentException("Expected request payload cannot be empty.", nameof(expectedRequest));
        }

        _exchanges.Add(new WireExchange(expectedRequest, response, delay));
        return this;
    }

    public WireFixturePlayer AddExchanges(IEnumerable<WireExchange> exchanges)
    {
        ArgumentNullException.ThrowIfNull(exchanges);
        foreach (WireExchange exchange in exchanges)
        {
            _exchanges.Add(exchange);
        }

        return this;
    }

    public async Task<WireReplayResult> ReplayAsync(
        FaultInjectionConnectionContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        long bytesReceived = 0;
        long bytesSent = 0;
        int completed = 0;

        for (int i = 0; i < _exchanges.Count; i++)
        {
            WireExchange exchange = _exchanges[i];
            byte[] actualRequest = await ReadExactAsync(context.PeerInput, exchange.ExpectedRequest.Length, ct);
            bytesReceived += actualRequest.Length;

            if (!actualRequest.AsSpan().SequenceEqual(exchange.ExpectedRequest.Span))
            {
                throw new InvalidOperationException(
                    $"Wire fixture mismatch at exchange #{i}: expected [{FormatHex(exchange.ExpectedRequest.Span)}] " +
                    $"but received [{FormatHex(actualRequest)}].");
            }

            if (exchange.Delay is { } delay && delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, _timeProvider, ct);
            }

            if (!exchange.ResponsePayload.IsEmpty)
            {
                await context.WriteInboundAsync(exchange.ResponsePayload, ct);
                bytesSent += exchange.ResponsePayload.Length;
            }

            completed++;
        }

        return new WireReplayResult(completed, bytesReceived, bytesSent);
    }

    public static byte[] ParseHex(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            throw new FormatException("Hex string cannot be null or whitespace.");
        }

        var bytes = new List<byte>(hex.Length / 2);
        int highNibble = -1;

        for (int i = 0; i < hex.Length; i++)
        {
            char c = hex[i];
            if (char.IsWhiteSpace(c) || c == '-' || c == ':')
            {
                continue;
            }

            if (c == '0' && i + 1 < hex.Length && (hex[i + 1] == 'x' || hex[i + 1] == 'X'))
            {
                i++;
                continue;
            }

            if (!IsHexDigit(c))
            {
                throw new FormatException($"Invalid hex character '{c}' at index {i}.");
            }

            int nibble = ParseNibble(c);
            if (highNibble < 0)
            {
                highNibble = nibble;
            }
            else
            {
                bytes.Add((byte)((highNibble << 4) | nibble));
                highNibble = -1;
            }
        }

        if (highNibble >= 0 || bytes.Count == 0)
        {
            throw new FormatException("Hex payload must contain a non-empty, even number of hex digits.");
        }

        return [.. bytes];
    }

    public static string FormatHex(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(bytes.Length * 3 - 1);
        for (int i = 0; i < bytes.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(bytes[i].ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static async Task<byte[]> ReadExactAsync(PipeReader reader, int expectedLength, CancellationToken ct)
    {
        while (true)
        {
            ReadResult result = await reader.ReadAsync(ct);
            ReadOnlySequence<byte> buffer = result.Buffer;

            if (buffer.Length >= expectedLength)
            {
                byte[] captured = buffer.Slice(0, expectedLength).ToArray();
                reader.AdvanceTo(buffer.GetPosition(expectedLength));
                return captured;
            }

            reader.AdvanceTo(buffer.Start, buffer.End);
            if (result.IsCompleted || result.IsCanceled)
            {
                throw new EndOfStreamException(
                    $"Expected {expectedLength} outbound bytes from peer, but stream ended with {buffer.Length} bytes.");
            }
        }
    }

    private static bool IsHexDigit(char c) =>
        (c >= '0' && c <= '9') ||
        (c >= 'a' && c <= 'f') ||
        (c >= 'A' && c <= 'F');

    private static int ParseNibble(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => throw new FormatException($"Invalid hex character '{c}'.")
    };
}
