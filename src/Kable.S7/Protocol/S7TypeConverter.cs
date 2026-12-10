namespace Kable.S7.Protocol;

using System;
using System.Buffers.Binary;
using System.Text;

/// <summary>
/// Zero-reflection Span-based encoders and decoders for Siemens S7 complex wire types
/// (<c>STRING</c>, <c>WSTRING</c>, <c>DATE_AND_TIME</c>, and <c>S5TIME</c>).
/// </summary>
public static class S7TypeConverter
{
    public const int MaxS7StringLength = 254;
    public const int MaxWStringLength = 16382;
    public const int DateAndTimeByteLength = 8;
    public const int S5TimeByteLength = 2;

    public static string DecodeS7String(ReadOnlySpan<byte> source)
    {
        if (source.Length < 2)
        {
            throw new ArgumentException("S7 STRING buffer must be at least 2 bytes.", nameof(source));
        }

        int maxLen = source[0];
        int curLen = source[1];
        int actualLen = Math.Min(curLen, source.Length - 2);
        if (maxLen > 0)
        {
            actualLen = Math.Min(actualLen, maxLen);
        }

        return actualLen == 0 ? string.Empty : Encoding.ASCII.GetString(source.Slice(2, actualLen));
    }

    public static int EncodeS7String(ReadOnlySpan<char> value, int maxLength, Span<byte> destination)
    {
        if (maxLength is < 0 or > MaxS7StringLength)
        {
            throw new ArgumentOutOfRangeException(nameof(maxLength), "S7 STRING maxLength must be between 0 and 254.");
        }

        if (value.Length > maxLength)
        {
            throw new ArgumentOutOfRangeException(nameof(value), $"String length ({value.Length}) exceeds S7 STRING maxLength ({maxLength}).");
        }

        int totalBytes = 2 + maxLength;
        if (destination.Length < totalBytes)
        {
            throw new ArgumentException($"Destination span must be at least {totalBytes} bytes.", nameof(destination));
        }

        destination[0] = (byte)maxLength;
        destination[1] = (byte)value.Length;
        if (!value.IsEmpty)
        {
            Encoding.ASCII.GetBytes(value, destination.Slice(2, value.Length));
        }

        if (value.Length < maxLength)
        {
            destination.Slice(2 + value.Length, maxLength - value.Length).Clear();
        }

        return totalBytes;
    }

    public static string DecodeWString(ReadOnlySpan<byte> source)
    {
        if (source.Length < 4)
        {
            throw new ArgumentException("S7 WSTRING buffer must be at least 4 bytes.", nameof(source));
        }

        ushort maxLen = BinaryPrimitives.ReadUInt16BigEndian(source.Slice(0, 2));
        ushort curLen = BinaryPrimitives.ReadUInt16BigEndian(source.Slice(2, 2));
        int availableChars = (source.Length - 4) / 2;
        int actualLen = Math.Min(curLen, availableChars);
        if (maxLen > 0)
        {
            actualLen = Math.Min(actualLen, maxLen);
        }

        return actualLen == 0 ? string.Empty : Encoding.BigEndianUnicode.GetString(source.Slice(4, actualLen * 2));
    }

    public static int EncodeWString(ReadOnlySpan<char> value, int maxLength, Span<byte> destination)
    {
        if (maxLength is < 0 or > MaxWStringLength)
        {
            throw new ArgumentOutOfRangeException(nameof(maxLength), $"S7 WSTRING maxLength must be between 0 and {MaxWStringLength}.");
        }

        if (value.Length > maxLength)
        {
            throw new ArgumentOutOfRangeException(nameof(value), $"String length ({value.Length}) exceeds S7 WSTRING maxLength ({maxLength}).");
        }

        int totalBytes = 4 + (maxLength * 2);
        if (destination.Length < totalBytes)
        {
            throw new ArgumentException($"Destination span must be at least {totalBytes} bytes.", nameof(destination));
        }

        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(0, 2), (ushort)maxLength);
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(2, 2), (ushort)value.Length);
        if (!value.IsEmpty)
        {
            Encoding.BigEndianUnicode.GetBytes(value, destination.Slice(4, value.Length * 2));
        }

        if (value.Length < maxLength)
        {
            destination.Slice(4 + (value.Length * 2), (maxLength - value.Length) * 2).Clear();
        }

        return totalBytes;
    }

    public static DateTime DecodeDateAndTime(ReadOnlySpan<byte> source)
    {
        if (source.Length < DateAndTimeByteLength)
        {
            throw new ArgumentException("S7 DATE_AND_TIME buffer must be at least 8 bytes.", nameof(source));
        }

        int rawYear = FromBcd(source[0]);
        int year = rawYear >= 90 ? 1900 + rawYear : 2000 + rawYear;
        int month = FromBcd(source[1]);
        int day = FromBcd(source[2]);
        int hour = FromBcd(source[3]);
        int minute = FromBcd(source[4]);
        int second = FromBcd(source[5]);
        int msHigh = FromBcd(source[6]);
        int msLow = source[7] >> 4;
        if (msLow > 9)
        {
            throw new FormatException("Invalid BCD millisecond nibble in S7 DATE_AND_TIME.");
        }

        int millisecond = (msHigh * 10) + msLow;
        return new DateTime(year, month, day, hour, minute, second, millisecond, DateTimeKind.Unspecified);
    }

    public static void EncodeDateAndTime(DateTime value, Span<byte> destination)
    {
        if (destination.Length < DateAndTimeByteLength)
        {
            throw new ArgumentException("Destination span must be at least 8 bytes.", nameof(destination));
        }

        if (value.Year is < 1990 or > 2089)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "S7 DATE_AND_TIME supports years 1990 through 2089.");
        }

        destination[0] = ToBcd(value.Year % 100);
        destination[1] = ToBcd(value.Month);
        destination[2] = ToBcd(value.Day);
        destination[3] = ToBcd(value.Hour);
        destination[4] = ToBcd(value.Minute);
        destination[5] = ToBcd(value.Second);
        destination[6] = ToBcd(value.Millisecond / 10);
        destination[7] = (byte)(((value.Millisecond % 10) << 4) | (((int)value.DayOfWeek + 1) & 0x0F));
    }

    public static TimeSpan DecodeS5Time(ReadOnlySpan<byte> source)
    {
        if (source.Length < S5TimeByteLength)
        {
            throw new ArgumentException("S7 S5TIME buffer must be at least 2 bytes.", nameof(source));
        }

        ushort raw = BinaryPrimitives.ReadUInt16BigEndian(source);
        int timeBase = (raw >> 12) & 0x03;
        int hundreds = (raw >> 8) & 0x0F;
        int tens = (raw >> 4) & 0x0F;
        int ones = raw & 0x0F;

        if (hundreds > 9 || tens > 9 || ones > 9)
        {
            throw new FormatException($"Invalid BCD digits in S5TIME word 0x{raw:X4}.");
        }

        long multiplierMs = timeBase switch
        {
            0 => 10,
            1 => 100,
            2 => 1000,
            _ => 10_000
        };

        long count = (hundreds * 100L) + (tens * 10L) + ones;
        return TimeSpan.FromMilliseconds(count * multiplierMs);
    }

    public static void EncodeS5Time(TimeSpan value, Span<byte> destination)
    {
        if (destination.Length < S5TimeByteLength)
        {
            throw new ArgumentException("Destination span must be at least 2 bytes.", nameof(destination));
        }

        if (value < TimeSpan.Zero || value > TimeSpan.FromSeconds(9990))
        {
            throw new ArgumentOutOfRangeException(nameof(value), "S7 S5TIME supports durations between 0 and 9990 seconds.");
        }

        long totalMs = (long)Math.Round(value.TotalMilliseconds);
        (int timeBase, int bcdValue) = totalMs switch
        {
            <= 9_990 => (0, (int)(totalMs / 10)),
            <= 99_900 => (1, (int)(totalMs / 100)),
            <= 999_000 => (2, (int)(totalMs / 1000)),
            _ => (3, (int)(totalMs / 10_000))
        };

        int hundreds = bcdValue / 100;
        int tens = (bcdValue / 10) % 10;
        int ones = bcdValue % 10;
        ushort raw = (ushort)((timeBase << 12) | (hundreds << 8) | (tens << 4) | ones);
        BinaryPrimitives.WriteUInt16BigEndian(destination, raw);
    }

    private static int FromBcd(byte bcd)
    {
        int high = (bcd >> 4) & 0x0F;
        int low = bcd & 0x0F;
        if (high > 9 || low > 9)
        {
            throw new FormatException($"Invalid BCD byte 0x{bcd:X2}.");
        }

        return (high * 10) + low;
    }

    private static byte ToBcd(int value)
        => (byte)(((value / 10) << 4) | (value % 10));
}
