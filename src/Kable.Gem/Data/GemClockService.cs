namespace Kable.Gem.Data;

using System;
using System.Globalization;
using System.Threading;
using Kable.Gem.Dialects;
using Kable.Hsms.Secs2;

/// <summary>
/// Manages SEMI E30 equipment clock formatting (S2F17/S2F18) and host time synchronization (S2F31/S2F32).
/// </summary>
public sealed class GemClockService
{
    private readonly TimeProvider _timeProvider;
    private long _offsetTicks;
    private int _useExtendedFormat = 1;

    public GemClockService(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public GemClockService(GemOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _timeProvider = options.TimeProvider ?? TimeProvider.System;
        _useExtendedFormat = options.Dialect.ClockFormat == GemClockFormat.Format16 ? 1 : 0;
    }

    /// <summary>
    /// Gets or sets whether 16-byte extended timestamps (YYYYMMDDhhmmsscc) are used instead of 12-byte (YYMMDDhhmmss).
    /// </summary>
    public bool UseExtendedFormat
    {
        get => Volatile.Read(ref _useExtendedFormat) != 0;
        set => Volatile.Write(ref _useExtendedFormat, value ? 1 : 0);
    }

    /// <summary>
    /// Gets or sets the clock timestamp format (<see cref="GemClockFormat.Format12"/> or <see cref="GemClockFormat.Format16"/>).
    /// </summary>
    public GemClockFormat ClockFormat
    {
        get => UseExtendedFormat ? GemClockFormat.Format16 : GemClockFormat.Format12;
        set => UseExtendedFormat = value == GemClockFormat.Format16;
    }

    /// <summary>Gets the current equipment UTC time including any host-synchronized clock offset.</summary>
    public DateTimeOffset UtcNow => _timeProvider.GetUtcNow().AddTicks(Interlocked.Read(ref _offsetTicks));

    /// <summary>Formats the current equipment time in SEMI E5 16-byte or 12-byte ASCII format.</summary>
    public string FormatTime(bool? extended = null)
    {
        DateTimeOffset now = UtcNow;
        if (extended ?? UseExtendedFormat)
        {
            int centiseconds = now.Millisecond / 10;
            return string.Create(CultureInfo.InvariantCulture, $"{now:yyyyMMddHHmmss}{centiseconds:00}");
        }

        return now.ToString("yyMMddHHmmss", CultureInfo.InvariantCulture);
    }

    /// <summary>Sets the virtual clock offset so <see cref="UtcNow"/> aligns with <paramref name="targetUtc"/>.</summary>
    public void SetTime(DateTimeOffset targetUtc)
    {
        long delta = targetUtc.ToUniversalTime().UtcTicks - _timeProvider.GetUtcNow().UtcTicks;
        Interlocked.Exchange(ref _offsetTicks, delta);
    }

    /// <summary>Handles S2F17 (Date and Time Request) and returns S2F18 ASCII timestamp.</summary>
    public SecsItem HandleS2F17(SecsItem? _ = null) => SecsItem.A(FormatTime());

    /// <summary>Handles S2F31 (Date and Time Set) and returns S2F32 TIACK (0 = OK, 1 = Error).</summary>
    public SecsItem HandleS2F31(SecsItem? body)
    {
        if (body is null || body.Format is not (SecsItemFormat.Ascii or SecsItemFormat.Jis8))
        {
            throw new FormatException("S2F31 body must be an ASCII timestamp item.");
        }

        string text = body.GetString();
        if (!TryParseSecsTime(text, out DateTimeOffset parsed))
        {
            return SecsItem.B(1);
        }

        SetTime(parsed);
        return SecsItem.B(0);
    }

    /// <summary>Attempts to parse a SEMI E5 12-byte or 16-byte ASCII timestamp.</summary>
    public static bool TryParseSecsTime(string? text, out DateTimeOffset timestamp)
    {
        timestamp = default;
        if (string.IsNullOrEmpty(text) || (text.Length != 12 && text.Length != 16))
        {
            return false;
        }

        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i]))
            {
                return false;
            }
        }

        if (text.Length == 16)
        {
            if (!DateTime.TryParseExact(
                text.AsSpan(0, 14),
                "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTime dt16))
            {
                return false;
            }

            if (!int.TryParse(text.AsSpan(14, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int centiseconds))
            {
                return false;
            }

            timestamp = new DateTimeOffset(DateTime.SpecifyKind(dt16, DateTimeKind.Utc)).AddMilliseconds(centiseconds * 10);
            return true;
        }

        if (!DateTime.TryParseExact(
            text.AsSpan(),
            "yyMMddHHmmss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTime dt12))
        {
            return false;
        }

        timestamp = new DateTimeOffset(DateTime.SpecifyKind(dt12, DateTimeKind.Utc));
        return true;
    }
}
