namespace Kable.Hsms.Protocol;

using System;
using System.Buffers.Binary;

/// <summary>
/// 10-byte SEMI E37 HSMS message header (big-endian network byte order).
/// </summary>
public readonly record struct HsmsHeader(
    ushort SessionId,
    byte HeaderByte2,
    byte HeaderByte3,
    byte PType,
    HsmsSType SType,
    uint SystemBytes)
{
    public const int HeaderSize = 10;
    public const ushort ControlSessionId = 0xFFFF;
    public const byte Secs2PType = 0;

    /// <summary>Gets whether the W-bit (reply expected) is set in HeaderByte2.</summary>
    public bool WBit => (HeaderByte2 & 0x80) != 0;

    /// <summary>Gets the 7-bit SECS-II Stream number from HeaderByte2.</summary>
    public byte Stream => (byte)(HeaderByte2 & 0x7F);

    /// <summary>Gets the SECS-II Function number from HeaderByte3.</summary>
    public byte Function => HeaderByte3;

    /// <summary>Gets the Select/Deselect response status code from HeaderByte3.</summary>
    public byte SelectStatus => HeaderByte3;

    /// <summary>Gets the Reject reason code from HeaderByte3.</summary>
    public byte RejectReason => HeaderByte3;

    /// <summary>Reads a 10-byte big-endian HSMS header from <paramref name="source"/>.</summary>
    public static HsmsHeader ReadFrom(ReadOnlySpan<byte> source)
    {
        if (source.Length < HeaderSize)
        {
            throw new ArgumentException($"HSMS header requires at least {HeaderSize} bytes.", nameof(source));
        }

        return new HsmsHeader(
            SessionId: BinaryPrimitives.ReadUInt16BigEndian(source.Slice(0, 2)),
            HeaderByte2: source[2],
            HeaderByte3: source[3],
            PType: source[4],
            SType: (HsmsSType)source[5],
            SystemBytes: BinaryPrimitives.ReadUInt32BigEndian(source.Slice(6, 4)));
    }

    /// <summary>Writes this 10-byte big-endian HSMS header into <paramref name="destination"/>.</summary>
    public void WriteTo(Span<byte> destination)
    {
        if (destination.Length < HeaderSize)
        {
            throw new ArgumentException($"HSMS header requires at least {HeaderSize} bytes.", nameof(destination));
        }

        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(0, 2), SessionId);
        destination[2] = HeaderByte2;
        destination[3] = HeaderByte3;
        destination[4] = PType;
        destination[5] = (byte)SType;
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(6, 4), SystemBytes);
    }

    /// <summary>Creates a SECS-II DataMessage header.</summary>
    public static HsmsHeader CreateData(
        ushort sessionId,
        byte stream,
        byte function,
        bool replyExpected,
        uint systemBytes)
    {
        if (stream > 0x7F)
        {
            throw new ArgumentOutOfRangeException(nameof(stream), "SECS-II stream must be 0..127.");
        }

        byte hb2 = (byte)((replyExpected ? 0x80 : 0x00) | (stream & 0x7F));
        return new HsmsHeader(sessionId, hb2, function, Secs2PType, HsmsSType.DataMessage, systemBytes);
    }

    /// <summary>Creates an HSMS control message header.</summary>
    public static HsmsHeader CreateControl(
        HsmsSType sType,
        uint systemBytes,
        ushort sessionId = ControlSessionId,
        byte headerByte2 = 0,
        byte headerByte3 = 0)
    {
        return new HsmsHeader(sessionId, headerByte2, headerByte3, Secs2PType, sType, systemBytes);
    }
}
