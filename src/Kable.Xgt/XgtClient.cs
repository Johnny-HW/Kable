namespace Kable.Xgt;

using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Xgt.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// KableSession-backed asynchronous LS ELECTRIC XGT FEnet Ethernet TCP client (default port 2004).
/// Supports full-duplex concurrent InvokeId correlation multiplexing.
/// </summary>
public sealed partial class XgtClient : IXgtClient
{
    private readonly Func<IDeviceSession<XgtFrame>>? _sessionFactory;
    private readonly XgtOptions _options;
    private readonly ILogger<XgtClient>? _logger;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly object _disposeSync = new();

    private IDeviceSession<XgtFrame>? _session;
    private Task? _disposeTask;
    private int _nextInvokeId;
    private int _disposed;

    public bool IsConnected => _session?.IsConnected ?? false;
    public TimeSpan DefaultTimeout { get; set; }

    public XgtClient(IDeviceSession<XgtFrame> session, IOptions<XgtOptions> options, ILogger<XgtClient>? logger = null)
        : this(session, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public XgtClient(IDeviceSession<XgtFrame> session, XgtOptions options, ILogger<XgtClient>? logger = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
        DefaultTimeout = options.Timeout;
    }

    public XgtClient(Func<IDeviceSession<XgtFrame>> sessionFactory, IOptions<XgtOptions> options, ILogger<XgtClient>? logger = null)
        : this(sessionFactory, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public XgtClient(Func<IDeviceSession<XgtFrame>> sessionFactory, XgtOptions options, ILogger<XgtClient>? logger = null)
    {
        _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
        DefaultTimeout = options.Timeout;
    }

    public XgtClient(XgtOptions options, ILogger<XgtClient>? logger = null)
        : this(() => XgtServiceCollectionExtensions.CreateDefaultSession(options), options, logger) { }

    public async Task<byte[]> ReadBytesAsync(string variable, int byteCount, CancellationToken ct = default)
    {
        if (byteCount <= 0 || byteCount > XgtProtocolConstants.MaxContinuousBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(byteCount),
                $"Byte count must be 1..{XgtProtocolConstants.MaxContinuousBytes}.");
        }

        byte[] payload = XgtInstructionBuilder.BuildReadContinuousRequest(variable, (ushort)byteCount);
        XgtFrame reply = await SendRequestAsync(payload, ct).ConfigureAwait(false);
        return XgtInstructionBuilder.ParseSingleReadResponse(reply.Payload.Span, XgtDataType.Continuous);
    }

    public async Task WriteBytesAsync(string variable, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        byte[] payload = XgtInstructionBuilder.BuildWriteContinuousRequest(variable, data.Span);
        XgtFrame reply = await SendRequestAsync(payload, ct).ConfigureAwait(false);
        XgtInstructionBuilder.ParseWriteResponse(reply.Payload.Span, XgtDataType.Continuous);
    }

    public async Task<ushort[]> ReadWordsAsync(string variable, int wordCount, CancellationToken ct = default)
    {
        int maxWords = XgtProtocolConstants.MaxContinuousBytes / 2;
        if (wordCount <= 0 || wordCount > maxWords)
        {
            throw new ArgumentOutOfRangeException(nameof(wordCount), $"Word count must be 1..{maxWords}.");
        }

        byte[] raw = await ReadBytesAsync(variable, wordCount * 2, ct).ConfigureAwait(false);
        if (raw.Length < wordCount * 2)
        {
            throw new XgtException(
                $"XGT continuous word read returned {raw.Length} bytes; expected {wordCount * 2} bytes.");
        }

        ushort[] words = new ushort[wordCount];
        for (int i = 0; i < wordCount; i++)
        {
            words[i] = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(i * 2, 2));
        }

        return words;
    }

    public async Task WriteWordsAsync(string variable, ReadOnlyMemory<ushort> words, CancellationToken ct = default)
    {
        int maxWords = XgtProtocolConstants.MaxContinuousBytes / 2;
        if (words.IsEmpty || words.Length > maxWords)
        {
            throw new ArgumentOutOfRangeException(nameof(words), $"Word count must be 1..{maxWords}.");
        }

        byte[] bytes = new byte[words.Length * 2];
        ReadOnlySpan<ushort> span = words.Span;
        for (int i = 0; i < span.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2, 2), span[i]);
        }

        await WriteBytesAsync(variable, bytes, ct).ConfigureAwait(false);
    }

    public async Task<bool> ReadBitAsync(string variable, CancellationToken ct = default)
    {
        string bitDevice = XgtVariable.Parse(variable).ToBitDeviceString();
        byte[] payload = XgtInstructionBuilder.BuildReadIndividualRequest([bitDevice]);
        XgtFrame reply = await SendRequestAsync(payload, ct).ConfigureAwait(false);
        byte[] data = XgtInstructionBuilder.ParseSingleReadResponse(reply.Payload.Span, XgtDataType.Bit);
        return data.Length > 0 && data[0] != 0;
    }

    public async Task WriteBitAsync(string variable, bool value, CancellationToken ct = default)
    {
        string bitDevice = XgtVariable.Parse(variable).ToBitDeviceString();
        byte[] payload = XgtInstructionBuilder.BuildWriteIndividualRequest(bitDevice, [value ? (byte)1 : (byte)0]);
        XgtFrame reply = await SendRequestAsync(payload, ct).ConfigureAwait(false);
        XgtInstructionBuilder.ParseWriteResponse(reply.Payload.Span, XgtDataType.Bit);
    }

    public async Task<byte[]> ReadVariableAsync(string variable, CancellationToken ct = default)
    {
        var parsed = XgtVariable.Parse(variable);
        byte[] payload = XgtInstructionBuilder.BuildReadIndividualRequest([parsed.ToVariableString()]);
        XgtFrame reply = await SendRequestAsync(payload, ct).ConfigureAwait(false);
        return XgtInstructionBuilder.ParseSingleReadResponse(reply.Payload.Span, parsed.DataType);
    }

    public async Task WriteVariableAsync(string variable, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        var parsed = XgtVariable.Parse(variable);
        byte[] payload = XgtInstructionBuilder.BuildWriteIndividualRequest(parsed.ToVariableString(), data.Span);
        XgtFrame reply = await SendRequestAsync(payload, ct).ConfigureAwait(false);
        XgtInstructionBuilder.ParseWriteResponse(reply.Payload.Span, parsed.DataType);
    }

    private async Task<XgtFrame> SendRequestAsync(byte[] payload, CancellationToken ct)
    {
        var session = RequireSession();
        var request = XgtFrame.CreateClientFrame(
            NextInvokeId(),
            payload,
            _options.CpuInfo,
            _options.PlcInfo,
            _options.FEnetPosition);

        return await session.RequestAsync<XgtFrame>(request, DefaultTimeout, ct).ConfigureAwait(false);
    }
}
