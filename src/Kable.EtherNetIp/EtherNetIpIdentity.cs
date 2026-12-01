namespace Kable.EtherNetIp;

/// <summary>
/// ODVA CIP Identity Object (Class 0x01, Instance 0x01) device descriptor.
/// </summary>
public sealed record EtherNetIpIdentity(
    ushort VendorId,
    ushort DeviceType,
    ushort ProductCode,
    byte RevisionMajor,
    byte RevisionMinor,
    ushort Status,
    uint SerialNumber,
    string ProductName,
    byte State = 0,
    ushort EncapsulationProtocolVersion = 1);
