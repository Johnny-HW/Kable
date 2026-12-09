namespace Kable.EtherNetIp;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.EtherNetIp.Protocol;
using Kable.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// KableSession-backed asynchronous ODVA EtherNet/IP Explicit Messaging client (TCP 44818).
/// </summary>
public sealed partial class EtherNetIpClient : IEtherNetIpClient
{
    private readonly Func<IDeviceSession<EipFrame>>? _sessionFactory;
    private readonly EtherNetIpOptions _options;
    private readonly ILogger<EtherNetIpClient>? _logger;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly object _disposeSync = new();

    private IDeviceSession<EipFrame>? _session;
    private Task? _disposeTask;
    private uint _sessionHandle;
    private long _nextSenderContext;
    private int _disposed;

    public bool IsConnected => _session?.IsConnected ?? false;
    public uint SessionHandle => _sessionHandle;
    public TimeSpan DefaultTimeout { get; set; }

    public EtherNetIpClient(IDeviceSession<EipFrame> session, IOptions<EtherNetIpOptions> options, ILogger<EtherNetIpClient>? logger = null)
        : this(session, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public EtherNetIpClient(IDeviceSession<EipFrame> session, EtherNetIpOptions options, ILogger<EtherNetIpClient>? logger = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
        DefaultTimeout = options.Timeout;
    }

    public EtherNetIpClient(Func<IDeviceSession<EipFrame>> sessionFactory, IOptions<EtherNetIpOptions> options, ILogger<EtherNetIpClient>? logger = null)
        : this(sessionFactory, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public EtherNetIpClient(Func<IDeviceSession<EipFrame>> sessionFactory, EtherNetIpOptions options, ILogger<EtherNetIpClient>? logger = null)
    {
        _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
        DefaultTimeout = options.Timeout;
    }

    public EtherNetIpClient(EtherNetIpOptions options, ILogger<EtherNetIpClient>? logger = null)
        : this(() => EtherNetIpServiceCollectionExtensions.CreateDefaultSession(options), options, logger) { }

    public async Task<EtherNetIpIdentity> ListIdentityAsync(CancellationToken ct = default)
    {
        var session = RequireSession();
        var req = EipFrame.CreateListIdentity(NextSenderContext());
        var reply = await session.RequestAsync<EipFrame>(req, DefaultTimeout, ct).ConfigureAwait(false);
        CipProtocol.EnsureEncapsulationSuccess(reply, EipCommand.ListIdentity);
        return CipIdentityParser.ParseListIdentityPayload(reply.Payload.Span);
    }

    public async Task<EtherNetIpIdentity> ReadIdentityAsync(CancellationToken ct = default)
    {
        var reply = await SendCipRequestAsync(
            (byte)CipServiceCode.GetAttributesAll,
            CipProtocol.IdentityClassId,
            instanceId: 1,
            attributeId: null,
            ReadOnlyMemory<byte>.Empty,
            ct).ConfigureAwait(false);

        return CipIdentityParser.ParseIdentityBody(reply.Data.Span);
    }

    public async Task<byte[]> GetAttributeSingleAsync(ushort classId, ushort instanceId, ushort attributeId, CancellationToken ct = default)
    {
        var reply = await SendCipRequestAsync(
            (byte)CipServiceCode.GetAttributeSingle,
            classId,
            instanceId,
            attributeId,
            ReadOnlyMemory<byte>.Empty,
            ct).ConfigureAwait(false);

        return reply.Data.ToArray();
    }

    public async Task SetAttributeSingleAsync(ushort classId, ushort instanceId, ushort attributeId, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        await SendCipRequestAsync(
            (byte)CipServiceCode.SetAttributeSingle,
            classId,
            instanceId,
            attributeId,
            data,
            ct).ConfigureAwait(false);
    }

    public Task<byte[]> ReadAssemblyAsync(ushort instanceId, CancellationToken ct = default)
        => GetAttributeSingleAsync(CipProtocol.AssemblyClassId, instanceId, CipProtocol.AssemblyDataAttributeId, ct);

    public Task WriteAssemblyAsync(ushort instanceId, ReadOnlyMemory<byte> data, CancellationToken ct = default)
        => SetAttributeSingleAsync(CipProtocol.AssemblyClassId, instanceId, CipProtocol.AssemblyDataAttributeId, data, ct);

    private async Task<CipReply> SendCipRequestAsync(byte service, ushort classId, ushort instanceId, ushort? attributeId, ReadOnlyMemory<byte> requestData, CancellationToken ct)
    {
        var session = RequireSession();
        if (_options.AutoRegisterSession && _sessionHandle == 0)
        {
            throw new EtherNetIpException("EtherNet/IP session is not registered. Call ConnectAsync() first.");
        }

        byte[] cipRequest = CipProtocol.BuildCipRequest(service, classId, instanceId, attributeId, requestData.Span);
        var frame = EipFrame.CreateSendRRData(_sessionHandle, CipProtocol.BuildSendRRDataPayload(cipRequest), NextSenderContext());
        var response = await session.RequestAsync<EipFrame>(frame, DefaultTimeout, ct).ConfigureAwait(false);

        CipProtocol.EnsureEncapsulationSuccess(response, EipCommand.SendRRData);
        var reply = CipProtocol.ParseSendRRDataReply(response.Payload.Span);
        CipProtocol.ValidateReply(reply, service, classId, instanceId);
        return reply;
    }

    private IDeviceSession<EipFrame> RequireSession()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _session ?? throw new DeviceDisconnectedException("EtherNet/IP session is not connected. Call ConnectAsync() first.");
    }

    private ulong NextSenderContext() => unchecked((ulong)Interlocked.Increment(ref _nextSenderContext));
}
