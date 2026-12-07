namespace Kable.S7.Protocol;

/// <summary>
/// Siemens S7comm over RFC1006 (ISO-on-TCP / COTP) wire protocol constants and enumerations.
/// </summary>
public static class S7ProtocolConstants
{
    public const int DefaultPort = 102;
    public const int TpktHeaderSize = 4;
    public const byte TpktVersion = 0x03;
    public const byte TpktReserved = 0x00;

    public const byte CotpConnectionRequest = 0xE0;
    public const byte CotpConnectionConfirm = 0xD0;
    public const byte CotpDisconnectRequest = 0x80;
    public const byte CotpData = 0xF0;
    public const byte CotpDataTpduEot = 0x80;

    public const byte CotpParamTpduSize = 0xC0;
    public const byte CotpParamSrcTsap = 0xC1;
    public const byte CotpParamDstTsap = 0xC2;
    public const byte DefaultCotpTpduSizeCode = 0x0A; // 1024 bytes

    public const byte S7Magic = 0x32;
    public const byte S7VarSpecType = 0x12;
    public const byte S7VarSpecLength = 0x0A;
    public const byte S7SyntaxIdAny = 0x10;

    public const int S7JobHeaderSize = 10;
    public const int S7AckDataHeaderSize = 12;
    public const int S7SetupCommParamSize = 8;
    public const int S7VarSpecItemSize = 12;
    public const int S7ReadVarResponseOverhead = 18;
    public const int S7WriteVarRequestOverhead = 28;
    public const int MaxBitAddress = 0x00FF_FFFF;
    public const ushort DefaultPduSize = 480;
    public const ushort DefaultLocalTsap = 0x0100;
}

/// <summary>S7comm ROSCTR (PDU type) identifiers.</summary>
public enum S7Rosctr : byte
{
    Job = 0x01,
    Ack = 0x02,
    AckData = 0x03,
    UserData = 0x07
}

/// <summary>S7comm function codes.</summary>
public enum S7Function : byte
{
    ReadVar = 0x04,
    WriteVar = 0x05,
    SetupComm = 0xF0
}

/// <summary>Siemens S7 memory area identifiers.</summary>
public enum S7Area : byte
{
    Counters = 0x1C,
    Timers = 0x1D,
    Inputs = 0x81,
    Outputs = 0x82,
    Flags = 0x83,
    DataBlock = 0x84
}

/// <summary>S7comm item return codes.</summary>
public enum S7ReturnCode : byte
{
    Reserved = 0x00,
    HardwareFault = 0x01,
    AccessingObjectNotAllowed = 0x03,
    InvalidAddress = 0x05,
    DataTypeNotSupported = 0x06,
    DataTypeInconsistent = 0x07,
    ObjectDoesNotExist = 0x0A,
    Success = 0xFF
}

/// <summary>S7comm parameter item transport sizes.</summary>
public enum S7TransportSize : byte
{
    Bit = 0x01,
    Byte = 0x02,
    Char = 0x03,
    Word = 0x04,
    Int = 0x05,
    DWord = 0x06,
    DInt = 0x07,
    Real = 0x08
}

/// <summary>S7comm data item transport sizes.</summary>
public enum S7DataTransportSize : byte
{
    Null = 0x00,
    Bit = 0x03,
    ByteWordDWord = 0x04,
    Integer = 0x05,
    Real = 0x07,
    OctetString = 0x09
}

/// <summary>S7 connection type byte used in remote TSAP calculation.</summary>
public enum S7ConnectionType : byte
{
    Pg = 0x01,
    Op = 0x02,
    Basic = 0x03
}
