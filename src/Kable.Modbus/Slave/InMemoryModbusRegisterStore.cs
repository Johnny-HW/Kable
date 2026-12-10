namespace Kable.Modbus.Slave;

using System;

/// <summary>Thread-safe in-memory implementation of <see cref="IModbusRegisterStore"/>.</summary>
public sealed class InMemoryModbusRegisterStore : IModbusRegisterStore
{
    private readonly bool[] _coils;
    private readonly bool[] _discreteInputs;
    private readonly ushort[] _holdingRegisters;
    private readonly ushort[] _inputRegisters;
    private readonly object _sync = new();

    public int CoilCount => _coils.Length;
    public int DiscreteInputCount => _discreteInputs.Length;
    public int HoldingRegisterCount => _holdingRegisters.Length;
    public int InputRegisterCount => _inputRegisters.Length;

    public event EventHandler<ModbusCoilChangedEventArgs>? CoilsChanged;
    public event EventHandler<ModbusRegisterChangedEventArgs>? HoldingRegistersChanged;

    public InMemoryModbusRegisterStore(
        int coilCount = 65536,
        int discreteInputCount = 65536,
        int holdingRegisterCount = 65536,
        int inputRegisterCount = 65536)
    {
        ValidateCapacity(coilCount, nameof(coilCount));
        ValidateCapacity(discreteInputCount, nameof(discreteInputCount));
        ValidateCapacity(holdingRegisterCount, nameof(holdingRegisterCount));
        ValidateCapacity(inputRegisterCount, nameof(inputRegisterCount));

        _coils = new bool[coilCount];
        _discreteInputs = new bool[discreteInputCount];
        _holdingRegisters = new ushort[holdingRegisterCount];
        _inputRegisters = new ushort[inputRegisterCount];
    }

    public bool GetCoil(ushort address)
    {
        lock (_sync)
        {
            ValidateIndex(address, _coils.Length, nameof(address));
            return _coils[address];
        }
    }

    public void SetCoil(ushort address, bool value) => TryWriteSingleCoil(address, value);

    public bool GetDiscreteInput(ushort address)
    {
        lock (_sync)
        {
            ValidateIndex(address, _discreteInputs.Length, nameof(address));
            return _discreteInputs[address];
        }
    }

    public void SetDiscreteInput(ushort address, bool value)
    {
        lock (_sync)
        {
            ValidateIndex(address, _discreteInputs.Length, nameof(address));
            _discreteInputs[address] = value;
        }
    }

    public ushort GetHoldingRegister(ushort address)
    {
        lock (_sync)
        {
            ValidateIndex(address, _holdingRegisters.Length, nameof(address));
            return _holdingRegisters[address];
        }
    }

    public void SetHoldingRegister(ushort address, ushort value) => TryWriteSingleRegister(address, value);

    public ushort GetInputRegister(ushort address)
    {
        lock (_sync)
        {
            ValidateIndex(address, _inputRegisters.Length, nameof(address));
            return _inputRegisters[address];
        }
    }

    public void SetInputRegister(ushort address, ushort value)
    {
        lock (_sync)
        {
            ValidateIndex(address, _inputRegisters.Length, nameof(address));
            _inputRegisters[address] = value;
        }
    }

    public bool TryReadCoils(ushort startAddress, ushort count, Span<bool> destination) =>
        TryRead(_coils, startAddress, count, destination);

    public bool TryReadDiscreteInputs(ushort startAddress, ushort count, Span<bool> destination) =>
        TryRead(_discreteInputs, startAddress, count, destination);

    public bool TryReadHoldingRegisters(ushort startAddress, ushort count, Span<ushort> destination) =>
        TryRead(_holdingRegisters, startAddress, count, destination);

    public bool TryReadInputRegisters(ushort startAddress, ushort count, Span<ushort> destination) =>
        TryRead(_inputRegisters, startAddress, count, destination);

    public bool TryWriteSingleCoil(ushort address, bool value)
    {
        lock (_sync)
        {
            if (address >= _coils.Length)
            {
                return false;
            }

            _coils[address] = value;
        }

        CoilsChanged?.Invoke(this, new ModbusCoilChangedEventArgs(address, 1));
        return true;
    }

    public bool TryWriteMultipleCoils(ushort startAddress, ReadOnlySpan<bool> values)
    {
        if (values.Length == 0 || values.Length > ushort.MaxValue)
        {
            return false;
        }

        lock (_sync)
        {
            if ((long)startAddress + values.Length > _coils.Length)
            {
                return false;
            }

            values.CopyTo(_coils.AsSpan(startAddress, values.Length));
        }

        CoilsChanged?.Invoke(this, new ModbusCoilChangedEventArgs(startAddress, (ushort)values.Length));
        return true;
    }

    public bool TryWriteSingleRegister(ushort address, ushort value)
    {
        lock (_sync)
        {
            if (address >= _holdingRegisters.Length)
            {
                return false;
            }

            _holdingRegisters[address] = value;
        }

        HoldingRegistersChanged?.Invoke(this, new ModbusRegisterChangedEventArgs(address, 1));
        return true;
    }

    public bool TryWriteMultipleRegisters(ushort startAddress, ReadOnlySpan<ushort> values)
    {
        if (values.Length == 0 || values.Length > ushort.MaxValue)
        {
            return false;
        }

        lock (_sync)
        {
            if ((long)startAddress + values.Length > _holdingRegisters.Length)
            {
                return false;
            }

            values.CopyTo(_holdingRegisters.AsSpan(startAddress, values.Length));
        }

        HoldingRegistersChanged?.Invoke(this, new ModbusRegisterChangedEventArgs(startAddress, (ushort)values.Length));
        return true;
    }

    public bool TryMaskWriteRegister(ushort address, ushort andMask, ushort orMask)
    {
        lock (_sync)
        {
            if (address >= _holdingRegisters.Length)
            {
                return false;
            }

            ushort current = _holdingRegisters[address];
            _holdingRegisters[address] = (ushort)((current & andMask) | (orMask & (ushort)~andMask));
        }

        HoldingRegistersChanged?.Invoke(this, new ModbusRegisterChangedEventArgs(address, 1));
        return true;
    }

    public bool TryReadWriteMultipleRegisters(
        ushort readStartAddress,
        ushort readCount,
        Span<ushort> readDestination,
        ushort writeStartAddress,
        ReadOnlySpan<ushort> writeValues)
    {
        if (readCount == 0 || writeValues.Length == 0 || writeValues.Length > ushort.MaxValue || readDestination.Length < readCount)
        {
            return false;
        }

        lock (_sync)
        {
            if ((long)writeStartAddress + writeValues.Length > _holdingRegisters.Length ||
                (long)readStartAddress + readCount > _holdingRegisters.Length)
            {
                return false;
            }

            writeValues.CopyTo(_holdingRegisters.AsSpan(writeStartAddress, writeValues.Length));
            _holdingRegisters.AsSpan(readStartAddress, readCount).CopyTo(readDestination);
        }

        HoldingRegistersChanged?.Invoke(this, new ModbusRegisterChangedEventArgs(writeStartAddress, (ushort)writeValues.Length));
        return true;
    }

    private bool TryRead<T>(T[] source, ushort startAddress, ushort count, Span<T> destination)
    {
        if (count == 0 || destination.Length < count)
        {
            return false;
        }

        lock (_sync)
        {
            if ((long)startAddress + count > source.Length)
            {
                return false;
            }

            source.AsSpan(startAddress, count).CopyTo(destination);
            return true;
        }
    }

    private static void ValidateCapacity(int capacity, string paramName)
    {
        if (capacity is < 0 or > 65536)
        {
            throw new ArgumentOutOfRangeException(paramName, capacity, "Capacity must be between 0 and 65536.");
        }
    }

    private static void ValidateIndex(ushort address, int length, string paramName)
    {
        if (address >= length)
        {
            throw new ArgumentOutOfRangeException(paramName, address, "Address exceeds configured store capacity.");
        }
    }
}
