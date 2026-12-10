namespace Kable.Gem.Models;

using System;
using System.Globalization;

/// <summary>
/// Represents a SEMI E30/GEM300 identifier (VID, CEID, RPTID, or ALID) stored as either a numeric <see cref="uint"/>
/// or a case-sensitive ASCII <see cref="string"/>.
/// </summary>
public readonly record struct GemId : IComparable<GemId>, IComparable
{
    private readonly uint _numericValue;
    private readonly string? _text;

    public GemId(uint numericValue)
    {
        _numericValue = numericValue;
        _text = null;
    }

    public GemId(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        _numericValue = 0;
        _text = text;
    }

    /// <summary>Gets whether this identifier holds a numeric unsigned 32-bit value.</summary>
    public bool IsNumeric => _text is null;

    /// <summary>Gets the numeric value when <see cref="IsNumeric"/> is <see langword="true"/>; otherwise 0.</summary>
    public uint NumericValue => _numericValue;

    /// <summary>Gets the ASCII text when <see cref="IsNumeric"/> is <see langword="false"/>; otherwise <see langword="null"/>.</summary>
    public string? Text => _text;

    public static GemId FromNumeric(uint value) => new(value);

    public static GemId FromAscii(string text) => new(text);

    public static implicit operator GemId(uint value) => new(value);

    public static implicit operator GemId(string text) => new(text);

    /// <summary>
    /// Parses a string representation into a numeric <see cref="GemId"/> if all digits fit <see cref="uint"/>,
    /// or an ASCII <see cref="GemId"/> otherwise.
    /// </summary>
    public static bool TryParse(string? text, out GemId id)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            id = default;
            return false;
        }

        if (uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint numeric))
        {
            id = new GemId(numeric);
            return true;
        }

        id = new GemId(text);
        return true;
    }

    public bool Equals(GemId other)
        => IsNumeric == other.IsNumeric &&
           (IsNumeric
               ? _numericValue == other._numericValue
               : string.Equals(_text, other._text, StringComparison.Ordinal));

    public override int GetHashCode()
        => IsNumeric
            ? HashCode.Combine(true, _numericValue)
            : HashCode.Combine(false, StringComparer.Ordinal.GetHashCode(_text!));

    public int CompareTo(GemId other)
    {
        if (IsNumeric != other.IsNumeric)
        {
            return IsNumeric ? -1 : 1;
        }

        return IsNumeric
            ? _numericValue.CompareTo(other._numericValue)
            : string.CompareOrdinal(_text, other._text);
    }

    public int CompareTo(object? obj)
    {
        if (obj is null)
        {
            return 1;
        }

        if (obj is not GemId other)
        {
            throw new ArgumentException($"Object must be of type {nameof(GemId)}.", nameof(obj));
        }

        return CompareTo(other);
    }

    public static bool operator <(GemId left, GemId right) => left.CompareTo(right) < 0;

    public static bool operator <=(GemId left, GemId right) => left.CompareTo(right) <= 0;

    public static bool operator >(GemId left, GemId right) => left.CompareTo(right) > 0;

    public static bool operator >=(GemId left, GemId right) => left.CompareTo(right) >= 0;

    public override string ToString()
        => _text ?? _numericValue.ToString(CultureInfo.InvariantCulture);
}
