namespace Kable.Melsec;

using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Engine.Lifecycle;
using Kable.Melsec.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// KableSession 기반의 고수준 미쓰비시 PLC 클라이언트.
/// D, W, R, M, X, Y 디바이스의 비동기 일괄 읽기/쓰기 및 에러 코드 처리를 제공합니다.
/// </summary>
public sealed class MelsecPlcClient : IMelsecPlcClient
{
    private const int MaxSlmp3EWriteWords = (ushort.MaxValue - 12) / 2;

    private readonly ManagedSessionLifecycle<Slmp3EFrame> _lifecycle;
    private readonly ILogger<MelsecPlcClient>? _logger;

    public bool IsConnected => _lifecycle.IsConnected;
    public byte NetworkNo { get; set; }
    public byte PcNo { get; set; }
    public TimeSpan DefaultTimeout { get; set; }

    public MelsecPlcClient(
        IDeviceSession<Slmp3EFrame> session,
        IOptions<MelsecOptions> options,
        ILogger<MelsecPlcClient>? logger = null)
        : this(session, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger)
    {
    }

    public MelsecPlcClient(
        IDeviceSession<Slmp3EFrame> session,
        MelsecOptions options,
        ILogger<MelsecPlcClient>? logger = null)
    {
        _lifecycle = new ManagedSessionLifecycle<Slmp3EFrame>(session);
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger;

        NetworkNo = options.NetworkNo;
        PcNo = options.PcNo;
        DefaultTimeout = options.Timeout;
    }

    public MelsecPlcClient(
        Func<IDeviceSession<Slmp3EFrame>> sessionFactory,
        IOptions<MelsecOptions> options,
        ILogger<MelsecPlcClient>? logger = null)
        : this(sessionFactory, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger)
    {
    }

    public MelsecPlcClient(
        Func<IDeviceSession<Slmp3EFrame>> sessionFactory,
        MelsecOptions options,
        ILogger<MelsecPlcClient>? logger = null)
    {
        _lifecycle = new ManagedSessionLifecycle<Slmp3EFrame>(sessionFactory);
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger;

        NetworkNo = options.NetworkNo;
        PcNo = options.PcNo;
        DefaultTimeout = options.Timeout;
    }

    public MelsecPlcClient(MelsecOptions options, ILogger<MelsecPlcClient>? logger = null)
        : this(() => MelsecServiceCollectionExtensions.CreateDefaultSession(options), options, logger)
    {
    }

    public Task ConnectAsync(CancellationToken ct = default)
        => _lifecycle.ConnectAsync(ct: ct);

    public Task DisconnectAsync(CancellationToken ct = default)
        => _lifecycle.DisconnectAsync(ct: ct);

    public Task StartAsync(CancellationToken ct = default)
        => ConnectAsync(ct);

    /// <summary>
    /// 지정된 워드 디바이스(D, W, R 등)에서 count 개수만큼의 ushort 값을 일괄 읽어옵니다.
    /// </summary>
    public async Task<ushort[]> ReadWordsAsync(MelsecDeviceCode device, int headDeviceNo, ushort count, CancellationToken ct = default)
    {
        var session = RequireSession();
        var request = Slmp3EFrame.CreateReadDeviceRequest(
            device: device,
            headDeviceNo: headDeviceNo,
            devicePoints: count,
            isBitAccess: false,
            networkNo: NetworkNo,
            pcNo: PcNo);

        var response = await session.RequestAsync<Slmp3EFrame>(request, DefaultTimeout, ct).ConfigureAwait(false);

        if (!response.IsSuccess)
        {
            throw new MelsecException($"MELSEC PLC Error EndCode: 0x{response.EndCode:X4}", response.EndCode);
        }

        var span = response.Data.Span;
        if (span.Length != count * 2)
        {
            throw new MelsecException($"MELSEC read response length {span.Length} does not match requested {count * 2} bytes.");
        }

        int wordCount = span.Length / 2;
        var words = new ushort[wordCount];

        for (int i = 0; i < wordCount; i++)
        {
            words[i] = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(i * 2, 2));
        }

        return words;
    }

    /// <summary>
    /// 지정된 워드 디바이스(D, W, R 등)에 values 배열을 일괄 기록합니다.
    /// </summary>
    public async Task WriteWordsAsync(MelsecDeviceCode device, int headDeviceNo, ushort[] values, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length == 0 || values.Length > MaxSlmp3EWriteWords)
        {
            throw new ArgumentOutOfRangeException(nameof(values), $"Word count must be between 1 and {MaxSlmp3EWriteWords}.");
        }

        var session = RequireSession();
        var request = Slmp3EFrame.CreateWriteWordsRequest(
            device: device,
            headDeviceNo: headDeviceNo,
            values: values,
            networkNo: NetworkNo,
            pcNo: PcNo);

        var response = await session.RequestAsync<Slmp3EFrame>(request, DefaultTimeout, ct).ConfigureAwait(false);

        if (!response.IsSuccess)
        {
            throw new MelsecException($"MELSEC PLC Error EndCode: 0x{response.EndCode:X4}", response.EndCode);
        }

        if (!response.Data.IsEmpty)
        {
            throw new MelsecException("MELSEC write acknowledgement must not contain data.");
        }
    }

    public ValueTask DisposeAsync()
        => _lifecycle.DisposeAsync();

    private IDeviceSession<Slmp3EFrame> RequireSession()
        => _lifecycle.RequireSession("MELSEC session is not connected. Call ConnectAsync() first.");
}
