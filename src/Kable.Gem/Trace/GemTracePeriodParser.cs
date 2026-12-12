namespace Kable.Gem.Trace;

using System;
using System.Globalization;

/// <summary>
/// Parses SEMI E5 <c>DSPER</c> trace sampling period strings (<c>hhmmss</c> or <c>hhmmsscc</c>).
/// </summary>
public static class GemTracePeriodParser
{
    /// <summary>
    /// Attempts to parse a 6-character (<c>hhmmss</c>) or 8-character (<c>hhmmsscc</c>) SEMI E5 <c>DSPER</c> string.
    /// </summary>
    public static bool TryParse(string? dsper, out TimeSpan period)
    {
        period = default;
        if (string.IsNullOrEmpty(dsper) || (dsper.Length != 6 && dsper.Length != 8))
        {
            return false;
        }

        ReadOnlySpan<char> span = dsper.AsSpan();
        for (int i = 0; i < span.Length; i++)
        {
            if (!char.IsAsciiDigit(span[i]))
            {
                return false;
            }
        }

        if (!TryParseTwoDigits(span[..2], 23, out int hours) ||
            !TryParseTwoDigits(span.Slice(2, 2), 59, out int minutes) ||
            !TryParseTwoDigits(span.Slice(4, 2), 59, out int seconds))
        {
            return false;
        }

        int centiseconds = 0;
        if (span.Length == 8 && !TryParseTwoDigits(span.Slice(6, 2), 99, out centiseconds))
        {
            return false;
        }

        period = new TimeSpan(0, hours, minutes, seconds, centiseconds * 10);
        return true;
    }

    private static bool TryParseTwoDigits(ReadOnlySpan<char> digits, int maxValue, out int value)
    {
        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        return value >= 0 && value <= maxValue;
    }
}
