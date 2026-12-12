namespace Kable.Gem300.E142;

using System.Diagnostics.CodeAnalysis;

/// <summary>
/// SEMI E142 BinCode encoding formats supported in &lt;BinCodeMap BinType="..."&gt;.
/// </summary>
public enum E142BinCodeFormat
{
    Ascii = 0,
    Hexadecimal = 1,
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "SEMI E142 BinCodeFormat standard name.")]
    Decimal = 2,
    Integer2 = 3
}

/// <summary>
/// SEMI E142 coordinate origin location on a substrate map.
/// </summary>
public enum E142OriginLocation
{
    UpperLeft = 0,
    UpperRight = 1,
    LowerLeft = 2,
    LowerRight = 3,
    Center = 4
}

/// <summary>
/// SEMI E142 substrate map rotation angle in degrees.
/// </summary>
public enum E142Orientation
{
    Deg0 = 0,
    Deg90 = 90,
    Deg180 = 180,
    Deg270 = 270
}
