namespace Kable.Melsec.Protocol;

using System;
using System.Globalization;

/// <summary>
/// Parsed Mitsubishi SLMP device address following base-10 (D/M/R/ZR/Z/TN/CN/L/F/SM/SD)
/// vs base-16 (X/Y/B/W/SB/SW) addressing rules.
/// </summary>
public readonly record struct MelsecDeviceAddress(MelsecDeviceCode Device, int HeadDeviceNo)
{
    public static bool IsHexDevice(MelsecDeviceCode device) => device is
        MelsecDeviceCode.X or
        MelsecDeviceCode.Y or
        MelsecDeviceCode.B or
        MelsecDeviceCode.W or
        MelsecDeviceCode.SB or
        MelsecDeviceCode.SW;

    public static bool IsBitDevice(MelsecDeviceCode device) => device is
        MelsecDeviceCode.M or
        MelsecDeviceCode.SM or
        MelsecDeviceCode.X or
        MelsecDeviceCode.Y or
        MelsecDeviceCode.L or
        MelsecDeviceCode.F or
        MelsecDeviceCode.B or
        MelsecDeviceCode.SB or
        MelsecDeviceCode.TC or
        MelsecDeviceCode.TS or
        MelsecDeviceCode.CC or
        MelsecDeviceCode.CS;

    public static MelsecDeviceAddress Parse(string address)
    {
        if (!TryParse(address, out var result))
        {
            throw new ArgumentException($"Invalid MELSEC device address '{address}'.", nameof(address));
        }

        return result;
    }

    public static bool TryParse(string? address, out MelsecDeviceAddress result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(address))
        {
            return false;
        }

        ReadOnlySpan<char> span = address.AsSpan().Trim();
        if (!TryMatchPrefix(span, out MelsecDeviceCode device, out int prefixLength))
        {
            return false;
        }

        ReadOnlySpan<char> numberSpan = span.Slice(prefixLength);
        if (numberSpan.IsEmpty || char.IsWhiteSpace(numberSpan[0]) || char.IsWhiteSpace(numberSpan[^1]))
        {
            return false;
        }

        NumberStyles styles = IsHexDevice(device) ? NumberStyles.HexNumber : NumberStyles.None;
        if (!int.TryParse(numberSpan, styles, CultureInfo.InvariantCulture, out int headNo) || headNo < 0)
        {
            return false;
        }

        result = new MelsecDeviceAddress(device, headNo);
        return true;
    }

    public override string ToString()
    {
        string prefix = GetPrefix(Device);
        return IsHexDevice(Device)
            ? string.Create(CultureInfo.InvariantCulture, $"{prefix}{HeadDeviceNo:X}")
            : string.Create(CultureInfo.InvariantCulture, $"{prefix}{HeadDeviceNo}");
    }

    private static bool TryMatchPrefix(ReadOnlySpan<char> span, out MelsecDeviceCode device, out int prefixLength)
    {
        if (span.Length >= 2)
        {
            char c0 = char.ToUpperInvariant(span[0]);
            char c1 = char.ToUpperInvariant(span[1]);
            if (TryMatchTwoChar(c0, c1, out device))
            {
                prefixLength = 2;
                return true;
            }
        }

        if (span.Length >= 1 && TryMatchOneChar(char.ToUpperInvariant(span[0]), out device))
        {
            prefixLength = 1;
            return true;
        }

        device = default;
        prefixLength = 0;
        return false;
    }

    private static bool TryMatchTwoChar(char c0, char c1, out MelsecDeviceCode device)
    {
        switch (c0, c1)
        {
            case ('Z', 'R'): device = MelsecDeviceCode.ZR; return true;
            case ('T', 'N'): device = MelsecDeviceCode.TN; return true;
            case ('T', 'C'): device = MelsecDeviceCode.TC; return true;
            case ('T', 'S'): device = MelsecDeviceCode.TS; return true;
            case ('C', 'N'): device = MelsecDeviceCode.CN; return true;
            case ('C', 'C'): device = MelsecDeviceCode.CC; return true;
            case ('C', 'S'): device = MelsecDeviceCode.CS; return true;
            case ('S', 'B'): device = MelsecDeviceCode.SB; return true;
            case ('S', 'W'): device = MelsecDeviceCode.SW; return true;
            case ('S', 'M'): device = MelsecDeviceCode.SM; return true;
            case ('S', 'D'): device = MelsecDeviceCode.SD; return true;
            default: device = default; return false;
        }
    }

    private static bool TryMatchOneChar(char c0, out MelsecDeviceCode device)
    {
        switch (c0)
        {
            case 'D': device = MelsecDeviceCode.D; return true;
            case 'W': device = MelsecDeviceCode.W; return true;
            case 'R': device = MelsecDeviceCode.R; return true;
            case 'M': device = MelsecDeviceCode.M; return true;
            case 'X': device = MelsecDeviceCode.X; return true;
            case 'Y': device = MelsecDeviceCode.Y; return true;
            case 'L': device = MelsecDeviceCode.L; return true;
            case 'F': device = MelsecDeviceCode.F; return true;
            case 'B': device = MelsecDeviceCode.B; return true;
            case 'Z': device = MelsecDeviceCode.Z; return true;
            default: device = default; return false;
        }
    }

    private static string GetPrefix(MelsecDeviceCode device) => device switch
    {
        MelsecDeviceCode.D => "D",
        MelsecDeviceCode.W => "W",
        MelsecDeviceCode.R => "R",
        MelsecDeviceCode.ZR => "ZR",
        MelsecDeviceCode.SD => "SD",
        MelsecDeviceCode.SW => "SW",
        MelsecDeviceCode.TN => "TN",
        MelsecDeviceCode.CN => "CN",
        MelsecDeviceCode.Z => "Z",
        MelsecDeviceCode.M => "M",
        MelsecDeviceCode.SM => "SM",
        MelsecDeviceCode.X => "X",
        MelsecDeviceCode.Y => "Y",
        MelsecDeviceCode.L => "L",
        MelsecDeviceCode.F => "F",
        MelsecDeviceCode.B => "B",
        MelsecDeviceCode.SB => "SB",
        MelsecDeviceCode.TC => "TC",
        MelsecDeviceCode.TS => "TS",
        MelsecDeviceCode.CC => "CC",
        MelsecDeviceCode.CS => "CS",
        _ => device.ToString()
    };
}
