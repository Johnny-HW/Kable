namespace Kable.Modbus.Slave;

using System;

public sealed class ModbusCoilChangedEventArgs : EventArgs
{
    public ushort StartAddress { get; }
    public ushort Count { get; }

    public ModbusCoilChangedEventArgs(ushort startAddress, ushort count)
    {
        StartAddress = startAddress;
        Count = count;
    }
}

public sealed class ModbusRegisterChangedEventArgs : EventArgs
{
    public ushort StartAddress { get; }
    public ushort Count { get; }

    public ModbusRegisterChangedEventArgs(ushort startAddress, ushort count)
    {
        StartAddress = startAddress;
        Count = count;
    }
}

/// <summary>Thread-safe backing store for Modbus coils, discrete inputs, holding registers, and input registers.</summary>
public interface IModbusRegisterStore
{
    int CoilCount { get; }
    int DiscreteInputCount { get; }
    int HoldingRegisterCount { get; }
    int InputRegisterCount { get; }

    event EventHandler<ModbusCoilChangedEventArgs>? CoilsChanged;
    event EventHandler<ModbusRegisterChangedEventArgs>? HoldingRegistersChanged;

    bool TryReadCoils(ushort startAddress, ushort count, Span<bool> destination);
    bool TryReadDiscreteInputs(ushort startAddress, ushort count, Span<bool> destination);
    bool TryReadHoldingRegisters(ushort startAddress, ushort count, Span<ushort> destination);
    bool TryReadInputRegisters(ushort startAddress, ushort count, Span<ushort> destination);

    bool TryWriteSingleCoil(ushort address, bool value);
    bool TryWriteMultipleCoils(ushort startAddress, ReadOnlySpan<bool> values);
    bool TryWriteSingleRegister(ushort address, ushort value);
    bool TryWriteMultipleRegisters(ushort startAddress, ReadOnlySpan<ushort> values);
    bool TryMaskWriteRegister(ushort address, ushort andMask, ushort orMask);

    bool TryReadWriteMultipleRegisters(
        ushort readStartAddress,
        ushort readCount,
        Span<ushort> readDestination,
        ushort writeStartAddress,
        ReadOnlySpan<ushort> writeValues);
}
