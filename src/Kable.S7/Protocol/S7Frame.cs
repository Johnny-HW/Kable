namespace Kable.S7.Protocol;

using System;

/// <summary>
/// Represents a single RFC1006 TPKT + COTP frame optionally carrying an S7comm PDU.
/// </summary>
public sealed record S7Frame(byte CotpPduType, ReadOnlyMemory<byte> CotpBody, ReadOnlyMemory<byte> S7Pdu)
{
    private static readonly ReadOnlyMemory<byte> s_cotpDtBody = new byte[] { S7ProtocolConstants.CotpDataTpduEot };

    public bool IsCotpData => CotpPduType == S7ProtocolConstants.CotpData;

    /// <summary>Creates a COTP DT (0xF0) frame carrying an S7comm PDU.</summary>
    public static S7Frame CreateCotpData(ReadOnlyMemory<byte> s7Pdu)
        => new(S7ProtocolConstants.CotpData, s_cotpDtBody, s7Pdu);

    /// <summary>Creates a COTP control frame (CR 0xE0, CC 0xD0, DR 0x80) with no S7 PDU.</summary>
    public static S7Frame CreateCotpControl(byte cotpPduType, ReadOnlyMemory<byte> cotpBody)
        => new(cotpPduType, cotpBody, ReadOnlyMemory<byte>.Empty);
}
