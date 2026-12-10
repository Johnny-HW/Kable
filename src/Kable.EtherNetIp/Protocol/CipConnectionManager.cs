namespace Kable.EtherNetIp.Protocol;

using System;
using System.Buffers.Binary;

/// <summary>
/// Result returned from a CIP <c>ForwardOpen</c> (0x54) or <c>LargeForwardOpen</c> (0x5B) handshake.
/// </summary>
public sealed record CipConnectionResult(
    uint OToTConnectionId,
    uint TToOConnectionId,
    ushort ConnectionSerialNumber,
    ushort OriginatorVendorId,
    uint OriginatorSerialNumber,
    uint OToTApiMicros,
    uint TToOApiMicros);

/// <summary>
/// ODVA CIP Connection Manager (Class 0x06 / Instance 0x01) helpers for
/// ForwardOpen (0x54), LargeForwardOpen (0x5B), ForwardClose (0x4E), and SendUnitData (0x00A1/0x00B1).
/// </summary>
public static class CipConnectionManager
{
    public const ushort StandardConnectionThreshold = 511;
    private static readonly byte[] MessageRouterPath = [0x20, 0x02, 0x24, 0x01];

    public static byte[] BuildForwardOpenRequest(
        uint oToTConnectionId,
        uint tToOConnectionId,
        ushort connectionSerialNumber,
        ushort originatorVendorId,
        uint originatorSerialNumber,
        TimeSpan rpi,
        ushort maxConnectionSize,
        ReadOnlySpan<byte> routePath = default)
    {
        bool large = maxConnectionSize > StandardConnectionThreshold;
        return large
            ? BuildLargeForwardOpenRequest(
                oToTConnectionId, tToOConnectionId, connectionSerialNumber,
                originatorVendorId, originatorSerialNumber, rpi, maxConnectionSize, routePath)
            : BuildStandardForwardOpenRequest(
                oToTConnectionId, tToOConnectionId, connectionSerialNumber,
                originatorVendorId, originatorSerialNumber, rpi, maxConnectionSize, routePath);
    }

    public static byte[] BuildStandardForwardOpenRequest(
        uint oToTConnectionId,
        uint tToOConnectionId,
        ushort connectionSerialNumber,
        ushort originatorVendorId,
        uint originatorSerialNumber,
        TimeSpan rpi,
        ushort maxConnectionSize,
        ReadOnlySpan<byte> routePath = default)
    {
        if (maxConnectionSize > StandardConnectionThreshold)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxConnectionSize),
                $"Standard ForwardOpen supports at most {StandardConnectionThreshold} bytes.");
        }

        byte[] connectionPath = BuildConnectionPath(routePath);
        uint rpiMicros = ToRpiMicros(rpi);
        ushort connParams = (ushort)(0x4200 | (maxConnectionSize & 0x01FF));

        return FinalizeForwardOpen(
            (byte)CipServiceCode.ForwardOpen,
            oToTConnectionId, tToOConnectionId, connectionSerialNumber,
            originatorVendorId, originatorSerialNumber, rpiMicros,
            isLarge: false, connParams, connectionPath);
    }

    public static byte[] BuildLargeForwardOpenRequest(
        uint oToTConnectionId,
        uint tToOConnectionId,
        ushort connectionSerialNumber,
        ushort originatorVendorId,
        uint originatorSerialNumber,
        TimeSpan rpi,
        ushort maxConnectionSize,
        ReadOnlySpan<byte> routePath = default)
    {
        byte[] connectionPath = BuildConnectionPath(routePath);
        uint rpiMicros = ToRpiMicros(rpi);
        uint connParams = 0x4200_0000u | maxConnectionSize;

        return FinalizeForwardOpen(
            (byte)CipServiceCode.LargeForwardOpen,
            oToTConnectionId, tToOConnectionId, connectionSerialNumber,
            originatorVendorId, originatorSerialNumber, rpiMicros,
            isLarge: true, connParams, connectionPath);
    }

    public static byte[] BuildForwardCloseRequest(
        ushort connectionSerialNumber,
        ushort originatorVendorId,
        uint originatorSerialNumber,
        ReadOnlySpan<byte> routePath = default)
    {
        byte[] connectionPath = BuildConnectionPath(routePath);
        byte[] data = new byte[12 + connectionPath.Length];
        data[0] = 0x0A; // Priority/Time_tick
        data[1] = 0x0E; // Time-out_ticks
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2, 2), connectionSerialNumber);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4, 2), originatorVendorId);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(6, 4), originatorSerialNumber);
        data[10] = checked((byte)(connectionPath.Length / 2));
        data[11] = 0x00;
        connectionPath.CopyTo(data.AsSpan(12));

        return CipProtocol.BuildCipRequest(
            (byte)CipServiceCode.ForwardClose,
            CipProtocol.ConnectionManagerClassId,
            instanceId: 1,
            attributeId: null,
            data);
    }

    public static CipConnectionResult ParseForwardOpenReply(CipReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var data = reply.Data.Span;
        if (data.Length < 26)
        {
            throw new EtherNetIpException($"ForwardOpen reply too short ({data.Length} bytes).");
        }

        return new CipConnectionResult(
            OToTConnectionId: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0, 4)),
            TToOConnectionId: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4)),
            ConnectionSerialNumber: BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(8, 2)),
            OriginatorVendorId: BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(10, 2)),
            OriginatorSerialNumber: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(12, 4)),
            OToTApiMicros: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(16, 4)),
            TToOApiMicros: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(20, 4)));
    }

    public static byte[] BuildSendUnitDataPayload(
        uint oToTConnectionId,
        ushort sequenceCount,
        ReadOnlySpan<byte> cipRequest,
        uint interfaceHandle = 0,
        ushort timeout = 0)
    {
        byte[] payload = new byte[22 + cipRequest.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), interfaceHandle);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), timeout);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(8, 2), (ushort)CipCpfItemType.ConnectedAddress);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(10, 2), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(12, 4), oToTConnectionId);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(16, 2), (ushort)CipCpfItemType.ConnectedData);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(18, 2), checked((ushort)(2 + cipRequest.Length)));
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(20, 2), sequenceCount);
        cipRequest.CopyTo(payload.AsSpan(22));
        return payload;
    }

    public static CipReply ParseSendUnitDataReply(
        ReadOnlySpan<byte> encapsulationData,
        out uint connectionId,
        out ushort sequenceCount)
    {
        if (encapsulationData.Length < 8)
        {
            throw new EtherNetIpException("SendUnitData reply is shorter than the 8-byte CPF header.");
        }

        connectionId = 0;
        sequenceCount = 0;
        var reader = new CipCpfReader(encapsulationData, itemCountOffset: 6, "SendUnitData");
        while (reader.TryReadNext(out var itemType, out var item))
        {
            if (itemType == CipCpfItemType.ConnectedAddress && item.Length >= 4)
            {
                connectionId = BinaryPrimitives.ReadUInt32LittleEndian(item.Slice(0, 4));
            }
            else if (itemType == CipCpfItemType.ConnectedData)
            {
                if (item.Length < 6)
                {
                    throw new EtherNetIpException("SendUnitData ConnectedData item is shorter than sequence count + CIP header.");
                }

                sequenceCount = BinaryPrimitives.ReadUInt16LittleEndian(item.Slice(0, 2));
                return CipProtocol.ParseCipReply(item.Slice(2));
            }
        }

        throw new EtherNetIpException("SendUnitData reply did not contain a ConnectedData (0x00B1) item.");
    }

    private static byte[] FinalizeForwardOpen(
        byte service,
        uint oToTConnectionId,
        uint tToOConnectionId,
        ushort connectionSerialNumber,
        ushort originatorVendorId,
        uint originatorSerialNumber,
        uint rpiMicros,
        bool isLarge,
        uint connParams,
        byte[] connectionPath)
    {
        int paramSize = isLarge ? 4 : 2;
        byte[] data = new byte[22 + 4 + paramSize + 4 + paramSize + 2 + connectionPath.Length];
        WriteCommonOpenHeader(
            data, oToTConnectionId, tToOConnectionId, connectionSerialNumber,
            originatorVendorId, originatorSerialNumber);

        int offset = 22;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset, 4), rpiMicros);
        offset += 4;
        WriteParams(data.AsSpan(offset), isLarge, connParams);
        offset += paramSize;

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset, 4), rpiMicros);
        offset += 4;
        WriteParams(data.AsSpan(offset), isLarge, connParams);
        offset += paramSize;

        data[offset] = 0xA3;
        data[offset + 1] = checked((byte)(connectionPath.Length / 2));
        connectionPath.CopyTo(data.AsSpan(offset + 2));

        return CipProtocol.BuildCipRequest(
            service,
            CipProtocol.ConnectionManagerClassId,
            instanceId: 1,
            attributeId: null,
            data);
    }

    private static void WriteCommonOpenHeader(
        byte[] data,
        uint oToTConnectionId,
        uint tToOConnectionId,
        ushort connectionSerialNumber,
        ushort originatorVendorId,
        uint originatorSerialNumber)
    {
        data[0] = 0x0A; // Priority/Time_tick
        data[1] = 0x0E; // Time-out_ticks
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(2, 4), oToTConnectionId);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(6, 4), tToOConnectionId);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10, 2), connectionSerialNumber);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12, 2), originatorVendorId);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(14, 4), originatorSerialNumber);
        data[18] = 0x01; // Connection timeout multiplier (x8)
        data[19] = 0x00; // Reserved (3 bytes)
        data[20] = 0x00;
        data[21] = 0x00;
    }

    private static void WriteParams(Span<byte> dest, bool isLarge, uint connParams)
    {
        if (isLarge)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(0, 4), connParams);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(0, 2), (ushort)connParams);
        }
    }

    private static byte[] BuildConnectionPath(ReadOnlySpan<byte> routePath)
    {
        if (!routePath.IsEmpty && (routePath.Length & 1) != 0)
        {
            throw new ArgumentException("RoutePath must be even-byte aligned.", nameof(routePath));
        }

        byte[] path = new byte[routePath.Length + MessageRouterPath.Length];
        if (!routePath.IsEmpty)
        {
            routePath.CopyTo(path);
        }

        MessageRouterPath.CopyTo(path.AsSpan(routePath.Length));
        return path;
    }

    private static uint ToRpiMicros(TimeSpan rpi)
    {
        long micros = (long)(rpi.TotalMilliseconds * 1000.0);
        return micros <= 0 ? 100_000u : (uint)Math.Min(uint.MaxValue, micros);
    }
}
