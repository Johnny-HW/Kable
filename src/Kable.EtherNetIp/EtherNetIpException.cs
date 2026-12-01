namespace Kable.EtherNetIp;

using System;
using System.Collections.Generic;
using Kable.Exceptions;
using Kable.Localization;

/// <summary>
/// Exception thrown when an EtherNet/IP Encapsulation or CIP Explicit Messaging error occurs.
/// </summary>
public sealed class EtherNetIpException : KableException
{
    public uint EncapsulationStatus { get; }
    public byte CipGeneralStatus { get; }
    public IReadOnlyList<ushort> CipAdditionalStatus { get; }

    public EtherNetIpException(
        string message,
        uint encapsulationStatus = 0,
        byte cipGeneralStatus = 0,
        IReadOnlyList<ushort>? cipAdditionalStatus = null)
        : base(KableErrorCode.HardwareFault, message)
    {
        EncapsulationStatus = encapsulationStatus;
        CipGeneralStatus = cipGeneralStatus;
        CipAdditionalStatus = cipAdditionalStatus ?? [];
    }

    public EtherNetIpException(
        string message,
        Exception innerException,
        uint encapsulationStatus = 0,
        byte cipGeneralStatus = 0,
        IReadOnlyList<ushort>? cipAdditionalStatus = null)
        : base(KableErrorCode.HardwareFault, message, innerException)
    {
        EncapsulationStatus = encapsulationStatus;
        CipGeneralStatus = cipGeneralStatus;
        CipAdditionalStatus = cipAdditionalStatus ?? [];
    }
}
