namespace Kable.Gem.Terminal;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.Abstractions;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

/// <summary>
/// Event payload raised when the equipment receives a host terminal display message (S10F3/S10F5).
/// </summary>
public sealed class GemTerminalMessageEventArgs : EventArgs
{
    public GemTerminalMessageEventArgs(byte terminalId, IReadOnlyList<string> lines, bool isMultiBlock)
    {
        ArgumentNullException.ThrowIfNull(lines);
        TerminalId = terminalId;
        Lines = lines;
        IsMultiBlock = isMultiBlock;
    }

    public byte TerminalId { get; }
    public IReadOnlyList<string> Lines { get; }
    public bool IsMultiBlock { get; }
    public string Text => Lines.Count == 1 ? Lines[0] : string.Join(Environment.NewLine, Lines);

    /// <summary>
    /// ACKC10 acknowledgement code returned to the host (0 = accepted, 1 = will not display, 2 = terminal unavailable).
    /// </summary>
    public byte AcknowledgeCode { get; set; }
}

/// <summary>
/// Handles SEMI E30 Stream 10 terminal services (S10F1, S10F3/4, S10F5/6).
/// </summary>
public sealed class GemTerminalManager
{
    public const byte AckAccepted = 0;
    public const byte AckWillNotDisplay = 1;
    public const byte AckTerminalNotAvailable = 2;

    public event EventHandler<GemTerminalMessageEventArgs>? TerminalMessageReceived;

    public Task<SecsItem?> HandleMessageAsync(HsmsMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();

        if (message.Header.Stream != 10)
        {
            throw new NotSupportedException($"GemTerminalManager only handles Stream 10 messages, received S{message.Header.Stream}F{message.Header.Function}.");
        }

        SecsItem? body;
        try
        {
            body = message.DecodeBody();
        }
        catch (ProtocolViolationException ex)
        {
            throw new FormatException("Malformed SECS-II body in Stream 10 message.", ex);
        }

        return message.Header.Function switch
        {
            3 => Task.FromResult<SecsItem?>(HandleS10F3Core(body)),
            5 => Task.FromResult<SecsItem?>(HandleS10F5Core(body)),
            _ => throw new NotSupportedException($"Unsupported Stream 10 function: S10F{message.Header.Function}.")
        };
    }

    public Task<SecsItem> HandleS10F3Async(SecsItem? body, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(HandleS10F3Core(body));
    }

    public Task<SecsItem> HandleS10F5Async(SecsItem? body, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(HandleS10F5Core(body));
    }

    public SecsItem HandleS10F3(SecsItem? body) => HandleS10F3Core(body);

    public SecsItem HandleS10F5(SecsItem? body) => HandleS10F5Core(body);

    private SecsItem HandleS10F3Core(SecsItem? body)
    {
        SecsItem list = RequireList(body, 2, "S10F3");
        byte tid = ReadTerminalId(list[0], "S10F3");
        string text = ReadText(list[1], "S10F3");

        var args = new GemTerminalMessageEventArgs(tid, [text], isMultiBlock: false);
        TerminalMessageReceived?.Invoke(this, args);
        return SecsItem.B(args.AcknowledgeCode);
    }

    private SecsItem HandleS10F5Core(SecsItem? body)
    {
        SecsItem list = RequireList(body, 2, "S10F5");
        byte tid = ReadTerminalId(list[0], "S10F5");
        SecsItem linesItem = RequireList(list[1], 0, "S10F5 lines");

        var lines = new string[linesItem.Count];
        for (int i = 0; i < lines.Length; i++)
        {
            lines[i] = ReadText(linesItem[i], "S10F5 line");
        }

        var args = new GemTerminalMessageEventArgs(tid, lines, isMultiBlock: true);
        TerminalMessageReceived?.Invoke(this, args);
        return SecsItem.B(args.AcknowledgeCode);
    }

    public SecsItem BuildS10F1(byte terminalId, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return SecsItem.L(SecsItem.B(terminalId), SecsItem.A(text));
    }

    public async Task<byte> SendTerminalRequestAsync(
        IGemTransport transport,
        byte terminalId,
        string text,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        SecsItem body = BuildS10F1(terminalId, text);

        HsmsMessage? reply = await transport.SendPrimaryAsync(
            stream: 10,
            function: 1,
            body: body,
            replyExpected: replyExpected,
            ct: ct).ConfigureAwait(false);

        if (!replyExpected || reply is null || !reply.HasBody)
        {
            return AckAccepted;
        }

        SecsItem? replyBody = reply.DecodeBody();
        if (replyBody is null || replyBody.Format is not (SecsItemFormat.Binary or SecsItemFormat.U1))
        {
            return AckAccepted;
        }

        ReadOnlySpan<byte> bytes = replyBody.GetBytes();
        return bytes.Length > 0 ? bytes[0] : AckAccepted;
    }

    private static SecsItem RequireList(SecsItem? item, int minCount, string context)
    {
        if (item is null || item.Format != SecsItemFormat.List || item.Count < minCount)
        {
            throw new FormatException($"{context} requires a SECS-II List with at least {minCount} item(s).");
        }

        return item;
    }

    private static byte ReadTerminalId(SecsItem item, string context)
    {
        if (item.Format is not (SecsItemFormat.Binary or SecsItemFormat.U1))
        {
            throw new FormatException($"{context} TID must be Binary or U1.");
        }

        ReadOnlySpan<byte> bytes = item.GetBytes();
        if (bytes.Length != 1)
        {
            throw new FormatException($"{context} TID must contain exactly 1 byte.");
        }

        return bytes[0];
    }

    private static string ReadText(SecsItem item, string context)
    {
        if (item.Format is not (SecsItemFormat.Ascii or SecsItemFormat.Jis8))
        {
            throw new FormatException($"{context} text must be ASCII or JIS-8.");
        }

        return item.GetString();
    }
}
