namespace Kable.S7.Protocol;

using System;

/// <summary>Descriptor for a single item in a multi-variable S7 read request.</summary>
public sealed record S7DataItem(
    S7Area Area,
    ushort DbNumber,
    int ByteOffset,
    int Length,
    byte BitOffset = 0,
    S7TransportSize TransportSize = S7TransportSize.Byte)
{
    public static S7DataItem FromAddress(string address, int length = 1)
    {
        var parsed = S7Address.Parse(address);
        if (parsed.Kind == S7AddressKind.Bit)
        {
            return new S7DataItem(parsed.Area, parsed.DbNumber, parsed.ByteOffset, 1, parsed.BitOffset, S7TransportSize.Bit);
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        return new S7DataItem(parsed.Area, parsed.DbNumber, parsed.ByteOffset, length, 0, S7TransportSize.Byte);
    }

    internal void Validate(string paramName)
    {
        S7PduBuilder.ValidateAddressArgs(Area, DbNumber, ByteOffset, BitOffset);
        if (Length <= 0)
        {
            throw new ArgumentOutOfRangeException(paramName, "Read item Length must be > 0.");
        }

        if (TransportSize == S7TransportSize.Bit && Length != 1)
        {
            throw new ArgumentOutOfRangeException(paramName, "Bit read item must have Length == 1.");
        }
    }
}

/// <summary>Descriptor for a single item in a multi-variable S7 write request.</summary>
public sealed record S7WriteItem(
    S7Area Area,
    ushort DbNumber,
    int ByteOffset,
    ReadOnlyMemory<byte> Data,
    byte BitOffset = 0,
    S7TransportSize TransportSize = S7TransportSize.Byte)
{
    public static S7WriteItem FromAddress(string address, ReadOnlyMemory<byte> data)
    {
        var parsed = S7Address.Parse(address);
        if (parsed.Kind == S7AddressKind.Bit)
        {
            if (data.Length != 1)
            {
                throw new ArgumentException("Bit write payload must be exactly 1 byte.", nameof(data));
            }

            return new S7WriteItem(parsed.Area, parsed.DbNumber, parsed.ByteOffset, data, parsed.BitOffset, S7TransportSize.Bit);
        }

        return new S7WriteItem(parsed.Area, parsed.DbNumber, parsed.ByteOffset, data, 0, S7TransportSize.Byte);
    }

    public static S7WriteItem FromBitAddress(string address, bool value)
    {
        var parsed = S7Address.Parse(address);
        if (parsed.Kind != S7AddressKind.Bit)
        {
            throw new ArgumentException($"Address '{address}' is not a bit address.", nameof(address));
        }

        return new S7WriteItem(
            parsed.Area,
            parsed.DbNumber,
            parsed.ByteOffset,
            new[] { value ? (byte)0x01 : (byte)0x00 },
            parsed.BitOffset,
            S7TransportSize.Bit);
    }

    internal void Validate(string paramName)
    {
        S7PduBuilder.ValidateAddressArgs(Area, DbNumber, ByteOffset, BitOffset);
        if (Data.IsEmpty)
        {
            throw new ArgumentException("Write item data cannot be empty.", paramName);
        }

        if (TransportSize == S7TransportSize.Bit && Data.Length != 1)
        {
            throw new ArgumentException("Bit write item must have exactly 1 byte of data.", paramName);
        }
    }
}

internal readonly record struct S7BatchSlice(int StartIndex, int Count, bool RequiresSingleItemChunking);
