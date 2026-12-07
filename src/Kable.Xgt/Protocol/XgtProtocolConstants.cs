namespace Kable.Xgt.Protocol;

using System;

/// <summary>
/// LS ELECTRIC XGT FEnet CPU type identifiers.
/// </summary>
public enum XgtCpuInfo : byte
{
    Xgk = 0xA0,
    Xgi = 0xA4,
    Xgr = 0xA8
}

/// <summary>
/// Frame direction indicator in the 20-byte XGT FEnet header.
/// </summary>
public enum XgtSourceOfFrame : byte
{
    PlcToClient = 0x11,
    ClientToPlc = 0x33
}

/// <summary>
/// LS ELECTRIC XGT FEnet application instruction command codes.
/// </summary>
public enum XgtCommand : ushort
{
    ReadRequest = 0x0054,
    ReadResponse = 0x0055,
    WriteRequest = 0x0058,
    WriteResponse = 0x0059
}

/// <summary>
/// LS ELECTRIC XGT FEnet operand data type codes.
/// </summary>
public enum XgtDataType : ushort
{
    Bit = 0x0000,
    Byte = 0x0001,
    Word = 0x0002,
    DWord = 0x0003,
    LWord = 0x0004,
    Continuous = 0x0014
}

/// <summary>
/// Wire-level protocol constants for LS ELECTRIC XGT FEnet TCP/IP communication.
/// </summary>
public static class XgtProtocolConstants
{
    public const int DefaultPort = 2004;
    public const int HeaderSize = 20;
    public const int CompanyIdLength = 10;
    public const int InstructionHeaderSize = 6;
    public const int MaxContinuousBytes = 1400;
    public const int MaxIndividualBlocks = 16;

    /// <summary>
    /// Fixed 10-byte Company ID header ("LSIS-XGT\0\0").
    /// </summary>
    public static ReadOnlySpan<byte> CompanyId => "LSIS-XGT\0\0"u8;
}
