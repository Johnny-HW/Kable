namespace Kable.Gem300.E142;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

/// <summary>
/// Parses, formats, and validates SEMI E142 bin grid rows across Ascii, Hexadecimal, Decimal, and Integer2 formats.
/// </summary>
public static class E142BinGridParser
{
    public static IReadOnlyList<string> ParseRow(string rowText, int expectedColumns, E142BinCodeFormat format)
    {
        ArgumentNullException.ThrowIfNull(rowText);
        if (expectedColumns <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedColumns), "Expected column count must be >= 1.");
        }

        string trimmed = rowText.Trim();
        List<string> tokens = format switch
        {
            E142BinCodeFormat.Ascii => ParseAsciiRow(trimmed, expectedColumns),
            E142BinCodeFormat.Hexadecimal => ParseFixedHexRow(trimmed, expectedColumns, width: 2),
            E142BinCodeFormat.Integer2 => ParseFixedHexRow(trimmed, expectedColumns, width: 4),
            E142BinCodeFormat.Decimal => ParseDecimalRow(trimmed, expectedColumns),
            _ => throw new FormatException($"Unsupported BinCodeFormat '{format}'.")
        };

        if (tokens.Count != expectedColumns)
        {
            throw new FormatException($"Expected {expectedColumns} bin codes in row, found {tokens.Count}.");
        }

        for (int i = 0; i < tokens.Count; i++)
        {
            ValidateBinCode(tokens[i], format);
        }

        return tokens;
    }

    public static string FormatRow(IReadOnlyList<string> rowCodes, E142BinCodeFormat format)
    {
        ArgumentNullException.ThrowIfNull(rowCodes);
        var sb = new StringBuilder(rowCodes.Count * 4);
        for (int i = 0; i < rowCodes.Count; i++)
        {
            string code = rowCodes[i];
            ValidateBinCode(code, format);
            if (format == E142BinCodeFormat.Decimal && i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(format is E142BinCodeFormat.Hexadecimal or E142BinCodeFormat.Integer2
                ? NormalizeHex(code, format == E142BinCodeFormat.Hexadecimal ? 2 : 4)
                : code);
        }

        return sb.ToString();
    }

    public static void ValidateBinCode(string code, E142BinCodeFormat format)
    {
        if (string.IsNullOrEmpty(code))
        {
            throw new FormatException($"Bin code cannot be empty for format '{format}'.");
        }

        switch (format)
        {
            case E142BinCodeFormat.Ascii:
                if (code.Length != 1 || code[0] < 0x20 || code[0] > 0x7E)
                {
                    throw new FormatException($"Invalid Ascii bin code '{code}'.");
                }
                break;

            case E142BinCodeFormat.Hexadecimal:
                if (code.Length is < 1 or > 2 || !IsHexString(code))
                {
                    throw new FormatException($"Invalid Hexadecimal bin code '{code}'.");
                }
                break;

            case E142BinCodeFormat.Integer2:
                if ((code.Length <= 4 && IsHexString(code)) || ushort.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                {
                    return;
                }

                throw new FormatException($"Invalid Integer2 bin code '{code}'.");

            case E142BinCodeFormat.Decimal:
                if (!uint.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                {
                    throw new FormatException($"Invalid Decimal bin code '{code}'.");
                }
                break;

            default:
                throw new FormatException($"Unsupported BinCodeFormat '{format}'.");
        }
    }

    private static List<string> ParseAsciiRow(string trimmed, int expectedColumns)
    {
        if (trimmed.Length == expectedColumns)
        {
            var chars = new List<string>(expectedColumns);
            for (int i = 0; i < trimmed.Length; i++)
            {
                chars.Add(trimmed[i].ToString());
            }

            return chars;
        }

        return SplitWhitespace(trimmed);
    }

    private static List<string> ParseFixedHexRow(string trimmed, int expectedColumns, int width)
    {
        if (!ContainsWhitespace(trimmed) && trimmed.Length == expectedColumns * width)
        {
            var result = new List<string>(expectedColumns);
            for (int i = 0; i < expectedColumns; i++)
            {
                result.Add(trimmed.Substring(i * width, width));
            }

            return result;
        }

        return SplitWhitespace(trimmed);
    }

    private static List<string> ParseDecimalRow(string trimmed, int expectedColumns)
    {
        if (!ContainsWhitespace(trimmed) && trimmed.Length == expectedColumns * 3)
        {
            var result = new List<string>(expectedColumns);
            for (int i = 0; i < expectedColumns; i++)
            {
                result.Add(trimmed.Substring(i * 3, 3));
            }

            return result;
        }

        return SplitWhitespace(trimmed);
    }

    private static List<string> SplitWhitespace(string text)
        => [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];

    private static bool ContainsWhitespace(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsHexString(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f')))
            {
                return false;
            }
        }

        return value.Length > 0;
    }

    private static string NormalizeHex(string code, int width)
    {
        if (code.Length == width && IsHexString(code))
        {
            return code.ToUpperInvariant();
        }

        ushort val = ushort.Parse(code, NumberStyles.None, CultureInfo.InvariantCulture);
        return val.ToString(width == 2 ? "X2" : "X4", CultureInfo.InvariantCulture);
    }
}
