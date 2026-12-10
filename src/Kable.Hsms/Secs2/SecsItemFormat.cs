namespace Kable.Hsms.Secs2;

/// <summary>
/// SEMI E5 SECS-II item format codes (upper 6 bits of the format byte, masked with 0xFC).
/// </summary>
public enum SecsItemFormat : byte
{
    List = 0x00,
    Binary = 0x20,
    Boolean = 0x24,
    Ascii = 0x40,
    Jis8 = 0x44,
    I8 = 0x60,
    I1 = 0x64,
    I2 = 0x68,
    I4 = 0x70,
    F8 = 0x80,
    F4 = 0x90,
    U8 = 0xA0,
    U1 = 0xA4,
    U2 = 0xA8,
    U4 = 0xB0
}
