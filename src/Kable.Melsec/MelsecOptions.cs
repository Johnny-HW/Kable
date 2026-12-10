namespace Kable.Melsec;

using System;
using System.Diagnostics.CodeAnalysis;

/// <summary>SLMP / MC Protocol binary frame format.</summary>
public enum MelsecFrameType
{
    Frame3E = 0,
    Frame4E = 1
}

/// <summary>Mitsubishi PLC series controlling device specifier width (QnA/L 3-byte vs iQ-R 4-byte).</summary>
public enum MelsecSeries
{
    [SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Matches Mitsubishi QnA/L series naming.")]
    QnA_L = 0,
    IqR = 1
}

public sealed class MelsecOptions
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5000;
    public byte NetworkNo { get; set; } = 0;
    public byte PcNo { get; set; } = 0xFF;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(3);
    public MelsecFrameType FrameType { get; set; } = MelsecFrameType.Frame3E;
    public MelsecSeries Series { get; set; } = MelsecSeries.QnA_L;
    public ushort MaxWordsPerFrame { get; set; } = 960;
    public ushort MaxBitsPerFrame { get; set; } = 3584;
}
