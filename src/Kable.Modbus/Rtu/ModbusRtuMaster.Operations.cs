namespace Kable.Modbus.Rtu;

using Kable.Modbus.Messages;
using Kable.Modbus.Protocol;

public sealed partial class ModbusRtuMaster
{
    public Task<bool[]> ReadCoilsAsync(ushort startAddress, ushort count, byte? unitId = null, CancellationToken ct = default) =>
        _operations.ReadCoilsAsync(startAddress, count, unitId, ct);

    public Task<bool[]> ReadDiscreteInputsAsync(ushort startAddress, ushort count, byte? unitId = null, CancellationToken ct = default) =>
        _operations.ReadDiscreteInputsAsync(startAddress, count, unitId, ct);

    public Task<ushort[]> ReadHoldingRegistersAsync(ushort startAddress, ushort count, byte? unitId = null, CancellationToken ct = default) =>
        _operations.ReadHoldingRegistersAsync(startAddress, count, unitId, ct);

    public Task<ushort[]> ReadInputRegistersAsync(ushort startAddress, ushort count, byte? unitId = null, CancellationToken ct = default) =>
        _operations.ReadInputRegistersAsync(startAddress, count, unitId, ct);

    public Task WriteSingleCoilAsync(ushort address, bool value, byte? unitId = null, CancellationToken ct = default)
    {
        byte targetUnit = unitId ?? DefaultUnitId;
        if (targetUnit == 0)
        {
            return SendBroadcastAsync(ModbusTcpMessage.CreateWriteSingleCoil(0, 0, address, value), ct);
        }

        return _operations.WriteSingleCoilAsync(address, value, unitId, ct);
    }

    public Task WriteSingleRegisterAsync(ushort address, ushort value, byte? unitId = null, CancellationToken ct = default)
    {
        byte targetUnit = unitId ?? DefaultUnitId;
        if (targetUnit == 0)
        {
            return SendBroadcastAsync(ModbusTcpMessage.CreateWriteSingleRegister(0, 0, address, value), ct);
        }

        return _operations.WriteSingleRegisterAsync(address, value, unitId, ct);
    }

    public Task WriteMultipleCoilsAsync(ushort startAddress, bool[] values, byte? unitId = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        byte targetUnit = unitId ?? DefaultUnitId;
        if (targetUnit == 0)
        {
            return SendBroadcastAsync(ModbusTcpMessage.CreateWriteMultipleCoils(0, 0, startAddress, values), ct);
        }

        return _operations.WriteMultipleCoilsAsync(startAddress, values, unitId, ct);
    }

    public Task WriteMultipleRegistersAsync(ushort startAddress, ushort[] values, byte? unitId = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        byte targetUnit = unitId ?? DefaultUnitId;
        if (targetUnit == 0)
        {
            ModbusValidation.Range(startAddress, values.Length, 123);
            return SendBroadcastAsync(ModbusTcpMessage.CreateWriteMultipleRegisters(0, 0, startAddress, values), ct);
        }

        return _operations.WriteMultipleRegistersAsync(startAddress, values, unitId, ct);
    }

    private Task SendBroadcastAsync(ModbusTcpMessage request, CancellationToken ct)
    {
        if (!_allowBroadcast)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "RTU broadcast (unit 0) is disabled.");
        }

        return _session.SendAsync(request, ct).AsTask();
    }
}
