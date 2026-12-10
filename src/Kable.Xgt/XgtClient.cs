namespace Kable.Xgt;

using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Engine.Lifecycle;
using Kable.Xgt.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// KableSession-backed asynchronous LS ELECTRIC XGT FEnet Ethernet TCP client (default port 2004).
/// Supports full-duplex concurrent InvokeId correlation multiplexing and automatic frame chunking.
/// </summary>
public sealed partial class XgtClient : IXgtClient
{
    private readonly ManagedSessionLifecycle<XgtFrame> _lifecycle;
    private readonly XgtOptions _options;
    private readonly ILogger<XgtClient>? _logger;

    private int _nextInvokeId;

    public bool IsConnected => _lifecycle.IsConnected;
    public TimeSpan DefaultTimeout { get; set; }

    public XgtClient(IDeviceSession<XgtFrame> session, IOptions<XgtOptions> options, ILogger<XgtClient>? logger = null)
        : this(session, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public XgtClient(IDeviceSession<XgtFrame> session, XgtOptions options, ILogger<XgtClient>? logger = null)
    {
        _lifecycle = new ManagedSessionLifecycle<XgtFrame>(session);
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
        DefaultTimeout = options.Timeout;
    }

    public XgtClient(Func<IDeviceSession<XgtFrame>> sessionFactory, IOptions<XgtOptions> options, ILogger<XgtClient>? logger = null)
        : this(sessionFactory, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public XgtClient(Func<IDeviceSession<XgtFrame>> sessionFactory, XgtOptions options, ILogger<XgtClient>? logger = null)
    {
        _lifecycle = new ManagedSessionLifecycle<XgtFrame>(sessionFactory);
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
        DefaultTimeout = options.Timeout;
    }

    public XgtClient(XgtOptions options, ILogger<XgtClient>? logger = null)
        : this(() => XgtServiceCollectionExtensions.CreateDefaultSession(options), options, logger) { }

    public async Task<byte[]> ReadBytesAsync(string variable, int byteCount, CancellationToken ct = default)
    {
        if (byteCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(byteCount), "Byte count must be positive.");
        }

        var baseVar = XgtVariable.Parse(variable);
        byte[] result = new byte[byteCount];
        int offset = 0;

        while (offset < byteCount)
        {
            int chunkCount = Math.Min(XgtProtocolConstants.MaxContinuousBytes, byteCount - offset);
            string chunkVar = baseVar.AddBytes(offset).ToByteDeviceString();
            byte[] payload = XgtInstructionBuilder.BuildReadContinuousRequest(chunkVar, (ushort)chunkCount);
            XgtFrame reply = await SendRequestAsync(payload, ct).ConfigureAwait(false);
            byte[] chunk = XgtInstructionBuilder.ParseSingleReadResponse(reply.Payload.Span, XgtDataType.Continuous);

            if (chunk.Length != chunkCount)
            {
                throw new XgtException(
                    $"XGT continuous byte read returned {chunk.Length} bytes; expected {chunkCount} bytes.");
            }

            chunk.CopyTo(result.AsSpan(offset));
            offset += chunkCount;
        }

        return result;
    }

    public async Task WriteBytesAsync(string variable, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (data.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(data), "Write data cannot be empty.");
        }

        var baseVar = XgtVariable.Parse(variable);
        int offset = 0;

        while (offset < data.Length)
        {
            int chunkCount = Math.Min(XgtProtocolConstants.MaxContinuousBytes, data.Length - offset);
            string chunkVar = baseVar.AddBytes(offset).ToByteDeviceString();
            byte[] payload = XgtInstructionBuilder.BuildWriteContinuousRequest(chunkVar, data.Span.Slice(offset, chunkCount));
            XgtFrame reply = await SendRequestAsync(payload, ct).ConfigureAwait(false);
            XgtInstructionBuilder.ParseWriteResponse(reply.Payload.Span, XgtDataType.Continuous);
            offset += chunkCount;
        }
    }

    public async Task<ushort[]> ReadWordsAsync(string variable, int wordCount, CancellationToken ct = default)
    {
        if (wordCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(wordCount), "Word count must be positive.");
        }

        int totalBytes = checked(wordCount * 2);
        byte[] raw = await ReadBytesAsync(variable, totalBytes, ct).ConfigureAwait(false);
        if (raw.Length < totalBytes)
        {
            throw new XgtException(
                $"XGT continuous word read returned {raw.Length} bytes; expected {totalBytes} bytes.");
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
        if (words.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(words), "Word count must be positive.");
        }

        byte[] bytes = new byte[checked(words.Length * 2)];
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
