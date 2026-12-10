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
/// SLMP 3E/4E, QnA/iQ-R, 워드/비트 일괄 읽기·쓰기 자동 청킹 및 에러 코드 처리를 제공합니다.
/// </summary>
public sealed partial class MelsecPlcClient : IMelsecPlcClient
{
    private readonly ManagedSessionLifecycle<Slmp3EFrame> _lifecycle;
    private readonly ILogger<MelsecPlcClient>? _logger;
    private int _nextSerialNo;

    public bool IsConnected => _lifecycle.IsConnected;
    public byte NetworkNo { get; set; }
    public byte PcNo { get; set; }
    public TimeSpan DefaultTimeout { get; set; }
    public MelsecFrameType FrameType { get; }
    public MelsecSeries Series { get; }
    public ushort MaxWordsPerFrame { get; set; }
    public ushort MaxBitsPerFrame { get; set; }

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
        FrameType = options.FrameType;
        Series = options.Series;
        MaxWordsPerFrame = options.MaxWordsPerFrame;
        MaxBitsPerFrame = options.MaxBitsPerFrame;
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
        FrameType = options.FrameType;
        Series = options.Series;
        MaxWordsPerFrame = options.MaxWordsPerFrame;
        MaxBitsPerFrame = options.MaxBitsPerFrame;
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

    public Task<ushort[]> ReadWordsAsync(MelsecDeviceCode device, int headDeviceNo, ushort count, CancellationToken ct = default)
        => ReadWordsAsync(device, headDeviceNo, (int)count, ct);

    /// <summary>
    /// 지정된 워드 디바이스에서 count 개수만큼의 ushort 값을 MaxWordsPerFrame 단위로 자동 청킹하여 읽어옵니다.
    /// </summary>
    public async Task<ushort[]> ReadWordsAsync(MelsecDeviceCode device, int headDeviceNo, int count, CancellationToken ct = default)
    {
        if (count <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Word count must be positive.");
        }

        if (MaxWordsPerFrame == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxWordsPerFrame), "MaxWordsPerFrame must be at least 1.");
        }

        if (headDeviceNo < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(headDeviceNo), "Head device number cannot be negative.");
        }

        var session = RequireSession();
        ushort[] words = new ushort[count];
        bool isBitDevice = MelsecDeviceAddress.IsBitDevice(device);
        int offset = 0;
        int currentHead = headDeviceNo;

        while (offset < count)
        {
            ushort chunkCount = (ushort)Math.Min(MaxWordsPerFrame, count - offset);
            var request = Slmp3EFrame.CreateReadDeviceRequest(
                device: device,
                headDeviceNo: currentHead,
                devicePoints: chunkCount,
                isBitAccess: false,
                networkNo: NetworkNo,
                pcNo: PcNo,
                frameType: FrameType,
                series: Series,
                serialNo: NextSerialNo());

            var response = await session.RequestAsync<Slmp3EFrame>(request, DefaultTimeout, ct).ConfigureAwait(false);
            ValidateResponseSuccess(response);

            ReadOnlySpan<byte> span = response.Data.Span;
            if (span.Length != chunkCount * 2)
            {
                throw new MelsecException($"MELSEC read response length {span.Length} does not match requested {chunkCount * 2} bytes.");
            }

            for (int i = 0; i < chunkCount; i++)
            {
                words[offset + i] = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(i * 2, 2));
            }

            offset += chunkCount;
            currentHead = checked(currentHead + (isBitDevice ? chunkCount * 16 : chunkCount));
        }

        return words;
    }

    /// <summary>
    /// 지정된 워드 디바이스에 values 배열을 MaxWordsPerFrame 단위로 자동 청킹하여 일괄 기록합니다.
    /// </summary>
    public async Task WriteWordsAsync(MelsecDeviceCode device, int headDeviceNo, ushort[] values, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(values), "Word count must be positive.");
        }

        if (MaxWordsPerFrame == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxWordsPerFrame), "MaxWordsPerFrame must be at least 1.");
        }

        if (headDeviceNo < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(headDeviceNo), "Head device number cannot be negative.");
        }

        var session = RequireSession();
        bool isBitDevice = MelsecDeviceAddress.IsBitDevice(device);
        int offset = 0;
        int currentHead = headDeviceNo;

        while (offset < values.Length)
        {
            ushort chunkCount = (ushort)Math.Min(MaxWordsPerFrame, values.Length - offset);
            var request = Slmp3EFrame.CreateWriteWordsRequest(
                device: device,
                headDeviceNo: currentHead,
                values: values.AsSpan(offset, chunkCount),
                networkNo: NetworkNo,
                pcNo: PcNo,
                frameType: FrameType,
                series: Series,
                serialNo: NextSerialNo());

            var response = await session.RequestAsync<Slmp3EFrame>(request, DefaultTimeout, ct).ConfigureAwait(false);
            ValidateWriteAck(response);

            offset += chunkCount;
            currentHead = checked(currentHead + (isBitDevice ? chunkCount * 16 : chunkCount));
        }
    }

    public ValueTask DisposeAsync()
        => _lifecycle.DisposeAsync();

    private IDeviceSession<Slmp3EFrame> RequireSession()
        => _lifecycle.RequireSession("MELSEC session is not connected. Call ConnectAsync() first.");

    private ushort NextSerialNo() =>
        FrameType == MelsecFrameType.Frame4E
            ? unchecked((ushort)Interlocked.Increment(ref _nextSerialNo))
            : (ushort)0;

    private static void ValidateResponseSuccess(Slmp3EFrame response)
    {
        if (!response.IsSuccess)
        {
            throw new MelsecException($"MELSEC PLC Error EndCode: 0x{response.EndCode:X4}", response.EndCode);
        }
    }

    private static void ValidateWriteAck(Slmp3EFrame response)
    {
        ValidateResponseSuccess(response);
        if (!response.Data.IsEmpty)
        {
            throw new MelsecException("MELSEC write acknowledgement must not contain data.");
        }
    }
}
