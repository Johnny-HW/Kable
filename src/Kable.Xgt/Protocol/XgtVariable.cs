namespace Kable.Xgt.Protocol;

using System;
using System.Globalization;

/// <summary>
/// Parsed LS ELECTRIC XGT direct variable address (e.g., "%MW100", "%DB200", "%MX0", "%DW10", "%MB0").
/// </summary>
public sealed record XgtVariable(char Area, XgtDataType DataType, int Address)
{
    private const string ValidAreas = "PMLKFTCDRZNUWS";

    public static XgtVariable Parse(string variable)
    {
        if (string.IsNullOrWhiteSpace(variable))
        {
            throw new ArgumentException("XGT variable name cannot be null or empty.", nameof(variable));
        }

        string trimmed = variable.Trim();
        if (trimmed.Length < 4 || trimmed[0] != '%')
        {
            throw new ArgumentException(
                $"Invalid XGT variable '{variable}'. Expected format '%<Area><Size><Address>' (e.g., '%MW100').",
                nameof(variable));
        }

        char area = char.ToUpperInvariant(trimmed[1]);
        if (!ValidAreas.Contains(area, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Unsupported XGT device area '{area}' in variable '{variable}'.",
                nameof(variable));
        }

        char sizeChar = char.ToUpperInvariant(trimmed[2]);
        XgtDataType dataType = sizeChar switch
        {
            'X' => XgtDataType.Bit,
            'B' => XgtDataType.Byte,
            'W' => XgtDataType.Word,
            'D' => XgtDataType.DWord,
            'L' => XgtDataType.LWord,
            _ => throw new ArgumentException(
                $"Unsupported XGT size specifier '{sizeChar}' in variable '{variable}'. Expected X, B, W, D, or L.",
                nameof(variable))
        };

        ReadOnlySpan<char> indexSpan = trimmed.AsSpan(3);
        int dotIndex = indexSpan.IndexOf('.');
        if (dotIndex < 0)
        {
            if (!int.TryParse(indexSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int address) || address < 0)
            {
                throw new ArgumentException($"Invalid XGT numeric address in variable '{variable}'.", nameof(variable));
            }

            return new XgtVariable(area, dataType, address);
        }

        if (dataType == XgtDataType.Bit)
        {
            throw new ArgumentException(
                $"Bit-type variable '{variable}' cannot also specify a dot bit offset.",
                nameof(variable));
        }

        ReadOnlySpan<char> baseSpan = indexSpan[..dotIndex];
        ReadOnlySpan<char> bitSpan = indexSpan[(dotIndex + 1)..];
        if (!int.TryParse(baseSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int baseAddr) ||
            !int.TryParse(bitSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int bitOffset))
        {
            throw new ArgumentException($"Invalid XGT bit-offset address in variable '{variable}'.", nameof(variable));
        }

        int bitsPerUnit = GetByteSize(dataType) * 8;
        if (bitOffset < 0 || bitOffset >= bitsPerUnit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(variable),
                $"Bit offset {bitOffset} in '{variable}' must be in range 0..{bitsPerUnit - 1}.");
        }

        int totalBitAddress = checked((baseAddr * bitsPerUnit) + bitOffset);
        return new XgtVariable(area, XgtDataType.Bit, totalBitAddress);
    }

    public static int GetByteSize(XgtDataType dataType) => dataType switch
    {
        XgtDataType.Bit => 1,
        XgtDataType.Byte => 1,
        XgtDataType.Word => 2,
        XgtDataType.DWord => 4,
        XgtDataType.LWord => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(dataType), $"DataType '{dataType}' has no fixed unit byte size.")
    };

    public static char GetSizeCode(XgtDataType dataType) => dataType switch
    {
        XgtDataType.Bit => 'X',
        XgtDataType.Byte => 'B',
        XgtDataType.Word => 'W',
        XgtDataType.DWord => 'D',
        XgtDataType.LWord => 'L',
        _ => throw new ArgumentOutOfRangeException(nameof(dataType), $"DataType '{dataType}' has no XGT size code.")
    };

    public string ToVariableString() => string.Create(
        CultureInfo.InvariantCulture,
        $"%{Area}{GetSizeCode(DataType)}{Address}");

    public int ToByteOffset() => DataType switch
    {
        XgtDataType.Bit => Address / 8,
        XgtDataType.Byte => Address,
        XgtDataType.Word => checked(Address * 2),
        XgtDataType.DWord => checked(Address * 4),
        XgtDataType.LWord => checked(Address * 8),
        _ => throw new InvalidOperationException($"Unsupported DataType '{DataType}'.")
    };

    public XgtVariable AddBytes(int byteOffset)
    {
        int targetByteOffset = checked(ToByteOffset() + byteOffset);
        if (targetByteOffset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(byteOffset), "Resulting byte offset cannot be negative.");
        }

        if (DataType == XgtDataType.Bit)
        {
            int newBitAddress = checked(Address + (byteOffset * 8));
            if (newBitAddress < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(byteOffset), "Resulting bit address cannot be negative.");
            }

            return new XgtVariable(Area, XgtDataType.Bit, newBitAddress);
        }

        int unitBytes = GetByteSize(DataType);
        if (byteOffset % unitBytes == 0)
        {
            int newAddress = checked(Address + (byteOffset / unitBytes));
            return new XgtVariable(Area, DataType, newAddress);
        }

        return new XgtVariable(Area, XgtDataType.Byte, targetByteOffset);
    }

    public XgtVariable AddWords(int wordOffset) => AddBytes(checked(wordOffset * 2));

    public string ToByteDeviceString()
        => string.Create(CultureInfo.InvariantCulture, $"%{Area}B{ToByteOffset()}");

    public string ToBitDeviceString()
    {
        if (DataType != XgtDataType.Bit)
        {
            throw new ArgumentException(
                $"Variable '{ToVariableString()}' is not a bit address. Use '%{Area}X...' or a '.bit' suffix.",
                nameof(DataType));
        }

        return string.Create(CultureInfo.InvariantCulture, $"%{Area}X{Address}");
    }
}
