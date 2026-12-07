namespace Kable.Hsms.Protocol;

/// <summary>
/// SEMI E37 HSMS Session Type (SType) field values.
/// </summary>
public enum HsmsSType : byte
{
    DataMessage = 0,
    SelectReq = 1,
    SelectRsp = 2,
    DeselectReq = 3,
    DeselectRsp = 4,
    LinktestReq = 5,
    LinktestRsp = 6,
    RejectReq = 7,
    SeparateReq = 9
}
