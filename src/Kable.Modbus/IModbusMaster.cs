namespace Kable.Modbus;

using System;
using System.Threading;
using System.Threading.Tasks;

public interface IModbusMaster : IAsyncDisposable
{
    bool IsConnected { get; }
    byte DefaultUnitId { get; set; }
    TimeSpan DefaultTimeout { get; set; }

    Task ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task StartAsync(CancellationToken ct = default);
    Task<bool[]> ReadDiscreteInputsAsync(ushort startAddress, ushort count, byte? unitId = null, CancellationToken ct = default);
    Task<ushort[]> ReadInputRegistersAsync(ushort startAddress, ushort count, byte? unitId = null, CancellationToken ct = default);
    Task<ushort[]> ReadHoldingRegistersAsync(ushort startAddress, ushort count, byte? unitId = null, CancellationToken ct = default);
    Task WriteSingleCoilAsync(ushort address, bool value, byte? unitId = null, CancellationToken ct = default);
    Task WriteSingleRegisterAsync(ushort address, ushort value, byte? unitId = null, CancellationToken ct = default);
    Task WriteMultipleRegistersAsync(ushort startAddress, ushort[] values, byte? unitId = null, CancellationToken ct = default);
}
