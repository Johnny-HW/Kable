namespace Kable.S7.Protocol;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

/// <summary>Access width category parsed from a symbolic S7 address.</summary>
public enum S7AddressKind
{
    Bit,
    Byte,
    Word,
    DWord
}

/// <summary>
/// Parsed and validated Siemens S7 memory address (e.g. DB1.DBB0, DB1.DBX0.3, MW10, I0.0, Q1.7).
/// </summary>
public sealed record S7Address(
    S7Area Area,
    ushort DbNumber,
    int ByteOffset,
    byte BitOffset,
    S7AddressKind Kind)
{
    /// <summary>24-bit S7 bit-level offset (<c>ByteOffset * 8 + BitOffset</c>).</summary>
    public int BitAddress => (ByteOffset * 8) + BitOffset;

    public static S7Address Parse(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!TryParse(address, out var parsed))
        {
            throw new FormatException($"Invalid S7 address '{address}'.");
        }

        return parsed;
    }

    public static bool TryParse(string? address, [NotNullWhen(true)] out S7Address? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(address))
        {
            return false;
        }

        ReadOnlySpan<char> span = address.AsSpan().Trim();
        if (span.Length < 3)
        {
            return false;
        }

        if (span.StartsWith("DB", StringComparison.OrdinalIgnoreCase))
        {
            return TryParseDataBlock(span, out result);
        }

        return TryParseDirectArea(span, out result);
    }

    private static bool TryParseDataBlock(ReadOnlySpan<char> span, [NotNullWhen(true)] out S7Address? result)
    {
        result = null;
        int dotIndex = span.IndexOf('.');
        if (dotIndex <= 2 || dotIndex >= span.Length - 1)
        {
            return false;
        }

        if (!ushort.TryParse(span.Slice(2, dotIndex - 2), NumberStyles.None, CultureInfo.InvariantCulture, out ushort dbNumber) ||
            dbNumber == 0)
        {
            return false;
        }

        ReadOnlySpan<char> member = span.Slice(dotIndex + 1);
        if (member.Length < 4 || !member.StartsWith("DB", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        char widthCode = char.ToUpperInvariant(member[2]);
        ReadOnlySpan<char> offsetSpan = member.Slice(3);
        return TryCreateFromWidth(S7Area.DataBlock, dbNumber, widthCode, offsetSpan, out result);
    }

    private static bool TryParseDirectArea(ReadOnlySpan<char> span, [NotNullWhen(true)] out S7Address? result)
    {
        result = null;
        S7Area? area = char.ToUpperInvariant(span[0]) switch
        {
            'I' => S7Area.Inputs,
            'Q' => S7Area.Outputs,
            'M' => S7Area.Flags,
            _ => null
        };

        if (area is null)
        {
            return false;
        }

        ReadOnlySpan<char> rest = span.Slice(1);
        if (rest.IsEmpty)
        {
            return false;
        }

        char first = char.ToUpperInvariant(rest[0]);
        if (first is 'B' or 'W' or 'D' or 'X')
        {
            return TryCreateFromWidth(area.Value, dbNumber: 0, first, rest.Slice(1), out result);
        }

        if (char.IsAsciiDigit(first))
        {
            return TryCreateBitAddress(area.Value, dbNumber: 0, rest, out result);
        }

        return false;
    }

    private static bool TryCreateFromWidth(
        S7Area area,
        ushort dbNumber,
        char widthCode,
        ReadOnlySpan<char> offsetSpan,
        [NotNullWhen(true)] out S7Address? result)
    {
        result = null;
        if (offsetSpan.IsEmpty)
        {
            return false;
        }

        if (widthCode == 'X')
        {
            return TryCreateBitAddress(area, dbNumber, offsetSpan, out result);
        }

        S7AddressKind? kind = widthCode switch
        {
            'B' => S7AddressKind.Byte,
            'W' => S7AddressKind.Word,
            'D' => S7AddressKind.DWord,
            _ => null
        };

        if (kind is null ||
            !int.TryParse(offsetSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int byteOffset) ||
            !IsValidOffset(byteOffset, bitOffset: 0))
        {
            return false;
        }

        result = new S7Address(area, dbNumber, byteOffset, BitOffset: 0, kind.Value);
        return true;
    }

    private static bool TryCreateBitAddress(
        S7Area area,
        ushort dbNumber,
        ReadOnlySpan<char> offsetSpan,
        [NotNullWhen(true)] out S7Address? result)
    {
        result = null;
        int dotIndex = offsetSpan.IndexOf('.');
        if (dotIndex <= 0 || dotIndex >= offsetSpan.Length - 1)
        {
            return false;
        }

        if (!int.TryParse(offsetSpan.Slice(0, dotIndex), NumberStyles.None, CultureInfo.InvariantCulture, out int byteOffset) ||
            !byte.TryParse(offsetSpan.Slice(dotIndex + 1), NumberStyles.None, CultureInfo.InvariantCulture, out byte bitOffset) ||
            !IsValidOffset(byteOffset, bitOffset))
        {
            return false;
        }

        result = new S7Address(area, dbNumber, byteOffset, bitOffset, S7AddressKind.Bit);
        return true;
    }

    private static bool IsValidOffset(int byteOffset, byte bitOffset)
        => byteOffset >= 0 &&
           bitOffset <= 7 &&
           ((long)byteOffset * 8 + bitOffset) <= S7ProtocolConstants.MaxBitAddress;
}
