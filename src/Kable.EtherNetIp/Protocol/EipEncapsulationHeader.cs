namespace Kable.EtherNetIp.Protocol;

using System;
using System.Buffers.Binary;

/// <summary>
/// 24-byte ODVA EtherNet/IP Encapsulation Header (all fields Little-Endian).
/// </summary>
public sealed record EipEncapsulationHeader(
    EipCommand Command,
    ushort Length,
    uint SessionHandle,
    uint Status,
    ulong SenderContext,
    uint Options)
{
    public const int HeaderSize = 24;

    public static EipEncapsulationHeader ReadFrom(ReadOnlySpan<byte> source)
    {
        if (source.Length < HeaderSize)
        {
            throw new ArgumentException($"Encapsulation header requires at least {HeaderSize} bytes.", nameof(source));
        }

        var command = (EipCommand)BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(0, 2));
        ushort length = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(2, 2));
        uint sessionHandle = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(4, 4));
        uint status = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(8, 4));
        ulong senderContext = BinaryPrimitives.ReadUInt64LittleEndian(source.Slice(12, 8));
        uint options = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(20, 4));

        return new EipEncapsulationHeader(command, length, sessionHandle, status, senderContext, options);
    }

    public void WriteTo(Span<byte> destination)
    {
        if (destination.Length < HeaderSize)
        {
            throw new ArgumentException($"Destination buffer requires at least {HeaderSize} bytes.", nameof(destination));
        }

        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0, 2), (ushort)Command);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), Length);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(4, 4), SessionHandle);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(8, 4), Status);
        BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(12, 8), SenderContext);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(20, 4), Options);
    }
}

/// <summary>
/// Complete EtherNet/IP Encapsulation frame containing the 24-byte header and payload.
/// </summary>
public sealed record EipFrame(EipEncapsulationHeader Header, ReadOnlyMemory<byte> Payload)
{
    public static EipFrame CreateNop(ReadOnlyMemory<byte> data = default, ulong senderContext = 0)
    {
        var header = new EipEncapsulationHeader(
            EipCommand.Nop,
            checked((ushort)data.Length),
            SessionHandle: 0,
            Status: 0,
            SenderContext: senderContext,
            Options: 0);
        return new EipFrame(header, data);
    }

    public static EipFrame CreateListIdentity(ulong senderContext = 0)
    {
        var header = new EipEncapsulationHeader(
            EipCommand.ListIdentity,
            Length: 0,
            SessionHandle: 0,
            Status: 0,
            SenderContext: senderContext,
            Options: 0);
        return new EipFrame(header, ReadOnlyMemory<byte>.Empty);
    }

    public static EipFrame CreateRegisterSession(
        ulong senderContext = 0,
        ushort protocolVersion = 1,
        ushort optionsFlags = 0)
    {
        byte[] payload = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0, 2), protocolVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2, 2), optionsFlags);

        var header = new EipEncapsulationHeader(
            EipCommand.RegisterSession,
            Length: 4,
            SessionHandle: 0,
            Status: 0,
            SenderContext: senderContext,
            Options: 0);
        return new EipFrame(header, payload);
    }

    public static EipFrame CreateUnregisterSession(uint sessionHandle, ulong senderContext = 0)
    {
        var header = new EipEncapsulationHeader(
            EipCommand.UnregisterSession,
            Length: 0,
            SessionHandle: sessionHandle,
            Status: 0,
            SenderContext: senderContext,
            Options: 0);
        return new EipFrame(header, ReadOnlyMemory<byte>.Empty);
    }

    public static EipFrame CreateSendRRData(uint sessionHandle, ReadOnlyMemory<byte> payload, ulong senderContext = 0)
    {
        var header = new EipEncapsulationHeader(
            EipCommand.SendRRData,
            checked((ushort)payload.Length),
            SessionHandle: sessionHandle,
            Status: 0,
            SenderContext: senderContext,
            Options: 0);
        return new EipFrame(header, payload);
    }

    public static EipFrame CreateSendUnitData(uint sessionHandle, ReadOnlyMemory<byte> payload, ulong senderContext = 0)
    {
        var header = new EipEncapsulationHeader(
            EipCommand.SendUnitData,
            checked((ushort)payload.Length),
            SessionHandle: sessionHandle,
            Status: 0,
            SenderContext: senderContext,
            Options: 0);
        return new EipFrame(header, payload);
    }
}
