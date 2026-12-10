namespace Kable.S7;

using System.Diagnostics.CodeAnalysis;

/// <summary>
/// Supported Siemens S7 PLC CPU families for connection preset configuration.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "S7 CPU model names follow Siemens S7-300/400/1200/1500/200Smart naming.")]
public enum S7CpuType
{
    S7_300 = 0,
    S7_400 = 1,
    S7_1200 = 2,
    S7_1500 = 3,
    S7_200Smart = 4,
    Logo8 = 5
}
