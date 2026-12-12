namespace Kable.Hsms.Secs1;

using System;

/// <summary>
/// Configuration options for <see cref="Secs1Session"/> (SEMI E4 SECS-I).
/// </summary>
public sealed record Secs1Options
{
    public const int DefaultMaxMessageSize = 16 * 1024 * 1024;

    /// <summary>15-bit SECS-I Device ID (0..32767).</summary>
    public ushort DeviceId { get; set; }

    /// <summary>
    /// <see langword="true"/> for Host (Master), <see langword="false"/> for Equipment (Slave).
    /// On simultaneous ENQ contention, Master yields to Equipment by sending EOT.
    /// </summary>
    public bool IsMaster { get; set; } = true;

    /// <summary>SEMI E4 T1 inter-character timeout (default 500 ms).</summary>
    public TimeSpan T1InterCharacterTimeout { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>SEMI E4 T2 protocol handshake timeout (default 10 s).</summary>
    public TimeSpan T2ProtocolTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>SEMI E4 T3 primary-to-secondary reply timeout (default 45 s).</summary>
    public TimeSpan T3ReplyTimeout { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>SEMI E4 T4 inter-block timeout for multi-block messages (default 45 s).</summary>
    public TimeSpan T4InterBlockTimeout { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>Maximum block transmission retries on NAK or T2 timeout (default 3).</summary>
    public int RetryLimit { get; set; } = 3;

    /// <summary>Maximum total reassembled SECS-II body size in bytes (default 16 MiB).</summary>
    public int MaxMessageSize { get; set; } = DefaultMaxMessageSize;

    /// <summary>Optional <see cref="System.TimeProvider"/> for deterministic timer testing.</summary>
    public TimeProvider? TimeProvider { get; set; }

    internal void Validate()
        => ValidateValues(
            DeviceId,
            T1InterCharacterTimeout,
            T2ProtocolTimeout,
            T3ReplyTimeout,
            T4InterBlockTimeout,
            RetryLimit,
            MaxMessageSize);

    private static void ValidateValues(
        ushort deviceId,
        TimeSpan t1InterCharacterTimeout,
        TimeSpan t2ProtocolTimeout,
        TimeSpan t3ReplyTimeout,
        TimeSpan t4InterBlockTimeout,
        int retryLimit,
        int maxMessageSize)
    {
        if (deviceId > Secs1BlockHeader.MaxDeviceId)
        {
            throw new ArgumentOutOfRangeException(
                nameof(deviceId),
                $"SECS-I DeviceId must be in range 0..{Secs1BlockHeader.MaxDeviceId}.");
        }

        ValidateNonNegative(t1InterCharacterTimeout, nameof(t1InterCharacterTimeout));
        ValidateNonNegative(t2ProtocolTimeout, nameof(t2ProtocolTimeout));
        ValidateNonNegative(t3ReplyTimeout, nameof(t3ReplyTimeout));
        ValidateNonNegative(t4InterBlockTimeout, nameof(t4InterBlockTimeout));

        if (retryLimit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(retryLimit), "RetryLimit must be non-negative.");
        }

        if (maxMessageSize < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxMessageSize), "MaxMessageSize must be non-negative.");
        }
    }

    private static void ValidateNonNegative(TimeSpan value, string paramName)
    {
        if (value < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(paramName, $"{paramName} must be non-negative.");
        }
    }
}
