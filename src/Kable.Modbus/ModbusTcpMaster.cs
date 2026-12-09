namespace Kable.Modbus;

using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Engine.Lifecycle;
using Kable.Modbus.Messages;
using Kable.Modbus.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// KableSession 기반의 고수준 Modbus-TCP 마스터 클라이언트.
/// 자동 Transaction ID 발급, 동시 다중 비동기 질의(Pipelining), 에러 감지를 제공합니다.
/// </summary>
public sealed partial class ModbusTcpMaster : IModbusCoilMaster
{
    private readonly ManagedSessionLifecycle<ModbusTcpMessage> _lifecycle;
    private readonly ILogger<ModbusTcpMaster>? _logger;
    private int _nextTransactionId;

    public bool IsConnected => _lifecycle.IsConnected;
    public byte DefaultUnitId { get; set; }
    public TimeSpan DefaultTimeout { get; set; }

    public ModbusTcpMaster(
        IDeviceSession<ModbusTcpMessage> session,
        IOptions<ModbusTcpOptions> options,
        ILogger<ModbusTcpMaster>? logger = null)
        : this(session, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger)
    {
    }

    public ModbusTcpMaster(
        IDeviceSession<ModbusTcpMessage> session,
        ModbusTcpOptions options,
        ILogger<ModbusTcpMaster>? logger = null)
    {
        _lifecycle = new ManagedSessionLifecycle<ModbusTcpMessage>(session);
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger;

        DefaultUnitId = options.DefaultUnitId;
        DefaultTimeout = options.Timeout;
    }

    public ModbusTcpMaster(
        Func<IDeviceSession<ModbusTcpMessage>> sessionFactory,
        IOptions<ModbusTcpOptions> options,
        ILogger<ModbusTcpMaster>? logger = null)
        : this(sessionFactory, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger)
    {
    }

    public ModbusTcpMaster(
        Func<IDeviceSession<ModbusTcpMessage>> sessionFactory,
        ModbusTcpOptions options,
        ILogger<ModbusTcpMaster>? logger = null)
    {
        _lifecycle = new ManagedSessionLifecycle<ModbusTcpMessage>(sessionFactory);
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger;

        DefaultUnitId = options.DefaultUnitId;
        DefaultTimeout = options.Timeout;
    }

    public ModbusTcpMaster(ModbusTcpOptions options, ILogger<ModbusTcpMaster>? logger = null)
        : this(() => ModbusServiceCollectionExtensions.CreateDefaultSession(options), options, logger)
    {
    }

    public Task ConnectAsync(CancellationToken ct = default)
        => _lifecycle.ConnectAsync(ct: ct);

    public Task DisconnectAsync(CancellationToken ct = default)
        => _lifecycle.DisconnectAsync(ct: ct);

    public Task StartAsync(CancellationToken ct = default)
        => ConnectAsync(ct);

    private ushort GetNextTransactionId()
        => (ushort)(Interlocked.Increment(ref _nextTransactionId) & 0xFFFF);

    /// <summary>
    /// FC02 Read Discrete Inputs 실행
    /// </summary>
    public async Task<bool[]> ReadDiscreteInputsAsync(ushort startAddress, ushort count, byte? unitId = null, CancellationToken ct = default)
    {
        ModbusValidation.Range(startAddress, count, 2000);
        var session = RequireSession();
        ushort transId = GetNextTransactionId();
        byte targetUnit = unitId ?? DefaultUnitId;
        var request = ModbusTcpMessage.CreateReadDiscreteInputs(transId, targetUnit, startAddress, count);

        var response = await session.RequestAsync<ModbusTcpMessage>(request, DefaultTimeout, ct).ConfigureAwait(false);

        ModbusValidation.Response(request, response);

        var span = response.Payload.Span;
        ValidateReadPayload(span, (count + 7) / 8);
        var bits = new bool[count];
        for (int i = 0; i < count; i++)
        {
            int byteIdx = 1 + (i / 8);
            int bitIdx = i % 8;
            bits[i] = (span[byteIdx] & (1 << bitIdx)) != 0;
        }

        return bits;
    }

    /// <summary>
    /// FC04 Read Input Registers 실행
    /// </summary>
    public async Task<ushort[]> ReadInputRegistersAsync(ushort startAddress, ushort count, byte? unitId = null, CancellationToken ct = default)
    {
        ModbusValidation.Range(startAddress, count, 125);
        var session = RequireSession();
        ushort transId = GetNextTransactionId();
        byte targetUnit = unitId ?? DefaultUnitId;
        var request = ModbusTcpMessage.CreateReadRegisters(transId, targetUnit, 0x04, startAddress, count);

        var response = await session.RequestAsync<ModbusTcpMessage>(request, DefaultTimeout, ct).ConfigureAwait(false);

        ModbusValidation.Response(request, response);

        var span = response.Payload.Span;
        ValidateReadPayload(span, count * 2);
        var registers = new ushort[count];

        for (int i = 0; i < count; i++)
        {
            registers[i] = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(1 + (i * 2), 2));
        }

        return registers;
    }

    /// <summary>
    /// FC05 Write Single Coil 실행
    /// </summary>
    public async Task WriteSingleCoilAsync(ushort address, bool value, byte? unitId = null, CancellationToken ct = default)
    {
        var session = RequireSession();
        ushort transId = GetNextTransactionId();
        byte targetUnit = unitId ?? DefaultUnitId;
        var request = ModbusTcpMessage.CreateWriteSingleCoil(transId, targetUnit, address, value);

        var response = await session.RequestAsync<ModbusTcpMessage>(request, DefaultTimeout, ct).ConfigureAwait(false);

        ModbusValidation.Response(request, response);
        ModbusValidation.WriteEcho(request, response);
    }

    /// <summary>
    /// FC03 Read Holding Registers 실행
    /// </summary>
    public async Task<ushort[]> ReadHoldingRegistersAsync(ushort startAddress, ushort count, byte? unitId = null, CancellationToken ct = default)
    {
        ModbusValidation.Range(startAddress, count, 125);
        var session = RequireSession();
        ushort transId = GetNextTransactionId();
        byte targetUnit = unitId ?? DefaultUnitId;
        var request = ModbusTcpMessage.CreateReadRegisters(transId, targetUnit, 0x03, startAddress, count);

        var response = await session.RequestAsync<ModbusTcpMessage>(request, DefaultTimeout, ct).ConfigureAwait(false);

        ModbusValidation.Response(request, response);

        // Response Payload: ByteCount(1) + RegisterValues(N * 2)
        var span = response.Payload.Span;
        ValidateReadPayload(span, count * 2);
        var registers = new ushort[count];

        for (int i = 0; i < count; i++)
        {
            registers[i] = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(1 + (i * 2), 2));
        }

        return registers;
    }

    /// <summary>
    /// FC06 Write Single Register 실행
    /// </summary>
    public async Task WriteSingleRegisterAsync(ushort address, ushort value, byte? unitId = null, CancellationToken ct = default)
    {
        var session = RequireSession();
        ushort transId = GetNextTransactionId();
        byte targetUnit = unitId ?? DefaultUnitId;
        var request = ModbusTcpMessage.CreateWriteSingleRegister(transId, targetUnit, address, value);

        var response = await session.RequestAsync<ModbusTcpMessage>(request, DefaultTimeout, ct).ConfigureAwait(false);

        ModbusValidation.Response(request, response);
        ModbusValidation.WriteEcho(request, response);
    }

    /// <summary>
    /// FC16 Write Multiple Registers 실행
    /// </summary>
    public async Task WriteMultipleRegistersAsync(ushort startAddress, ushort[] values, byte? unitId = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        ModbusValidation.Range(startAddress, values.Length, 123);
        var session = RequireSession();
        ushort transId = GetNextTransactionId();
        byte targetUnit = unitId ?? DefaultUnitId;
        var request = ModbusTcpMessage.CreateWriteMultipleRegisters(transId, targetUnit, startAddress, values);

        var response = await session.RequestAsync<ModbusTcpMessage>(request, DefaultTimeout, ct).ConfigureAwait(false);

        ModbusValidation.Response(request, response);
        ModbusValidation.WriteEcho(request, response);
    }

    private static void ValidateReadPayload(ReadOnlySpan<byte> payload, int expectedByteCount)
    {
        if (payload.Length != 1 + expectedByteCount || payload[0] != expectedByteCount)
        {
            throw new ModbusException("Modbus response byte count or payload length does not match the requested quantity.");
        }
    }

    public ValueTask DisposeAsync()
        => _lifecycle.DisposeAsync();

    private IDeviceSession<ModbusTcpMessage> RequireSession()
        => _lifecycle.RequireSession("Modbus TCP session is not connected. Call ConnectAsync() first.");
}
