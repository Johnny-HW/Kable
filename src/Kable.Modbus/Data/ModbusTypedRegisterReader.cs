namespace Kable.Modbus.Data;

using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal static class ModbusTypedRegisterReader
{
    internal static int GetRegistersPerElement<T>() where T : unmanaged
    {
        int size = Unsafe.SizeOf<T>();
        if (size == 1)
        {
            return 1;
        }

        if (size % 2 != 0)
        {
            throw new NotSupportedException($"Type '{typeof(T).Name}' with odd size {size} bytes is not supported.");
        }

        return size / 2;
    }

    internal static int GetTotalRegisterCount<T>(int elementCount) where T : unmanaged
    {
        if (elementCount <= 0)
        {
            return 0;
        }

        if (typeof(T) == typeof(byte) || typeof(T) == typeof(sbyte))
        {
            return (elementCount + 1) / 2;
        }

        return checked(elementCount * GetRegistersPerElement<T>());
    }

    internal static void DecodeChunk<T>(
        ReadOnlySpan<ushort> registers,
        Span<T> destination,
        PlcDataOrder order)
        where T : unmanaged
    {
        if (typeof(T) == typeof(ushort) || typeof(T) == typeof(short))
        {
            Span<ushort> target = MemoryMarshal.Cast<T, ushort>(destination);
            bool swap = order is PlcDataOrder.ByteSwap or PlcDataOrder.LittleEndian;
            for (int i = 0; i < target.Length; i++)
            {
                ushort word = registers[i];
                target[i] = swap ? SwapBytes(word) : word;
            }
            return;
        }

        if (typeof(T) == typeof(uint))
        {
            Span<uint> target = MemoryMarshal.Cast<T, uint>(destination);
            for (int i = 0; i < target.Length; i++)
            {
                target[i] = PlcRegisterConverter.ReadUInt32(registers.Slice(i * 2, 2), order);
            }
            return;
        }

        if (typeof(T) == typeof(int))
        {
            Span<int> target = MemoryMarshal.Cast<T, int>(destination);
            for (int i = 0; i < target.Length; i++)
            {
                target[i] = PlcRegisterConverter.ReadInt32(registers.Slice(i * 2, 2), order);
            }
            return;
        }

        if (typeof(T) == typeof(float))
        {
            Span<float> target = MemoryMarshal.Cast<T, float>(destination);
            for (int i = 0; i < target.Length; i++)
            {
                target[i] = PlcRegisterConverter.ReadSingle(registers.Slice(i * 2, 2), order);
            }
            return;
        }

        if (typeof(T) == typeof(double))
        {
            Span<double> target = MemoryMarshal.Cast<T, double>(destination);
            for (int i = 0; i < target.Length; i++)
            {
                target[i] = PlcRegisterConverter.ReadDouble(registers.Slice(i * 4, 4), order);
            }
            return;
        }

        if (typeof(T) == typeof(ulong) || typeof(T) == typeof(long))
        {
            Span<ulong> target = MemoryMarshal.Cast<T, ulong>(destination);
            for (int i = 0; i < target.Length; i++)
            {
                target[i] = ReadUInt64(registers.Slice(i * 4, 4), order);
            }
            return;
        }

        if (typeof(T) == typeof(byte) || typeof(T) == typeof(sbyte))
        {
            Span<byte> target = MemoryMarshal.Cast<T, byte>(destination);
            bool swap = order is PlcDataOrder.ByteSwap or PlcDataOrder.LittleEndian;
            for (int i = 0; i < target.Length; i++)
            {
                ushort word = registers[i / 2];
                bool high = (i % 2 == 0) ^ swap;
                target[i] = high ? (byte)(word >> 8) : (byte)word;
            }
            return;
        }

        DecodeStructWords(registers, destination, order);
    }

    internal static ulong ReadUInt64(ReadOnlySpan<ushort> registers, PlcDataOrder order)
    {
        uint first = PlcRegisterConverter.ReadUInt32(registers.Slice(0, 2), order);
        uint second = PlcRegisterConverter.ReadUInt32(registers.Slice(2, 2), order);
        bool reverseWords = order is PlcDataOrder.WordSwap or PlcDataOrder.LittleEndian;
        return reverseWords
            ? ((ulong)second << 32) | first
            : ((ulong)first << 32) | second;
    }

    internal static void WriteUInt64(ulong value, Span<ushort> destination, PlcDataOrder order)
    {
        bool reverseWords = order is PlcDataOrder.WordSwap or PlcDataOrder.LittleEndian;
        uint high = (uint)(value >> 32);
        uint low = (uint)value;
        if (reverseWords)
        {
            PlcRegisterConverter.WriteUInt32(low, destination.Slice(0, 2), order);
            PlcRegisterConverter.WriteUInt32(high, destination.Slice(2, 2), order);
        }
        else
        {
            PlcRegisterConverter.WriteUInt32(high, destination.Slice(0, 2), order);
            PlcRegisterConverter.WriteUInt32(low, destination.Slice(2, 2), order);
        }
    }

    internal static ushort SwapBytes(ushort word) => (ushort)((word << 8) | (word >> 8));

    private static void DecodeStructWords<T>(ReadOnlySpan<ushort> registers, Span<T> destination, PlcDataOrder order)
        where T : unmanaged
    {
        int regsPerElement = GetRegistersPerElement<T>();
        Span<ushort> targetWords = MemoryMarshal.Cast<T, ushort>(destination);
        bool reverseWords = order is PlcDataOrder.WordSwap or PlcDataOrder.LittleEndian;
        bool swapBytes = order is PlcDataOrder.ByteSwap or PlcDataOrder.LittleEndian;

        for (int elem = 0; elem < destination.Length; elem++)
        {
            int offset = elem * regsPerElement;
            for (int w = 0; w < regsPerElement; w++)
            {
                int srcWord = reverseWords ? regsPerElement - 1 - w : w;
                ushort value = registers[offset + srcWord];
                targetWords[offset + w] = swapBytes ? SwapBytes(value) : value;
            }
        }
    }
}
