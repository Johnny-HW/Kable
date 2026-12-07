namespace Kable.Xgt.Tests;

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using System.Threading;
using Kable.Xgt.Protocol;

internal sealed class MockXgtMemoryStore
{
    private readonly ConcurrentDictionary<char, byte[]> _memoryAreas = new();
    private readonly ConcurrentDictionary<string, (ushort Status, ushort Code)> _injectedErrors = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TimeSpan> _variableDelays = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _memoryLock = new();

    public TimeSpan DefaultDelay { get; set; } = TimeSpan.Zero;

    public void InjectError(string variable, ushort errorStatus, ushort errorCode)
        => _injectedErrors[XgtVariable.Parse(variable).ToVariableString()] = (errorStatus, errorCode);

    public void SetVariableDelay(string variable, TimeSpan delay)
        => _variableDelays[XgtVariable.Parse(variable).ToByteDeviceString()] = delay;

    public (byte[] Payload, TimeSpan Delay) Dispatch(ReadOnlySpan<byte> req)
    {
        var command = (XgtCommand)BinaryPrimitives.ReadUInt16LittleEndian(req.Slice(0, 2));
        var dataType = (XgtDataType)BinaryPrimitives.ReadUInt16LittleEndian(req.Slice(2, 2));
        ushort blockCount = BinaryPrimitives.ReadUInt16LittleEndian(req.Slice(6, 2));

        int offset = 8;
        ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(req.Slice(offset, 2));
        string firstVar = Encoding.ASCII.GetString(req.Slice(offset + 2, nameLen));
        XgtVariable parsedFirst = XgtVariable.Parse(firstVar);

        TimeSpan delay = _variableDelays.TryGetValue(parsedFirst.ToByteDeviceString(), out TimeSpan customDelay)
            ? customDelay
            : DefaultDelay;

        XgtCommand rspCmd = command == XgtCommand.ReadRequest ? XgtCommand.ReadResponse : XgtCommand.WriteResponse;
        if (_injectedErrors.TryGetValue(parsedFirst.ToVariableString(), out var err))
        {
            return (BuildErrorPayload(rspCmd, dataType, err.Status, err.Code), delay);
        }

        if (command == XgtCommand.ReadRequest && dataType == XgtDataType.Continuous)
        {
            ushort byteCount = BinaryPrimitives.ReadUInt16LittleEndian(req.Slice(offset + 2 + nameLen, 2));
            byte[] data = ReadAreaBytes(parsedFirst, byteCount);
            return (BuildReadSuccessPayload(dataType, [data]), delay);
        }

        if (command == XgtCommand.ReadRequest)
        {
            var blocks = new byte[blockCount][];
            int cursor = 8;
            for (int i = 0; i < blockCount; i++)
            {
                ushort len = BinaryPrimitives.ReadUInt16LittleEndian(req.Slice(cursor, 2));
                string varName = Encoding.ASCII.GetString(req.Slice(cursor + 2, len));
                cursor += 2 + len;
                blocks[i] = ReadIndividualVariable(XgtVariable.Parse(varName));
            }
            return (BuildReadSuccessPayload(dataType, blocks), delay);
        }

        if (command == XgtCommand.WriteRequest && dataType == XgtDataType.Continuous)
        {
            int dataOffset = offset + 2 + nameLen;
            ushort dataLen = BinaryPrimitives.ReadUInt16LittleEndian(req.Slice(dataOffset, 2));
            WriteAreaBytes(parsedFirst, req.Slice(dataOffset + 2, dataLen));
            return (BuildWriteSuccessPayload(dataType, 1), delay);
        }

        int writeCursor = 8;
        for (int i = 0; i < blockCount; i++)
        {
            ushort len = BinaryPrimitives.ReadUInt16LittleEndian(req.Slice(writeCursor, 2));
            string varName = Encoding.ASCII.GetString(req.Slice(writeCursor + 2, len));
            writeCursor += 2 + len;
            ushort dataLen = BinaryPrimitives.ReadUInt16LittleEndian(req.Slice(writeCursor, 2));
            writeCursor += 2;
            WriteIndividualVariable(XgtVariable.Parse(varName), req.Slice(writeCursor, dataLen));
            writeCursor += dataLen;
        }
        return (BuildWriteSuccessPayload(dataType, blockCount), delay);
    }

    private byte[] ReadIndividualVariable(XgtVariable variable)
    {
        lock (_memoryLock)
        {
            byte[] area = GetAreaBuffer(variable.Area);
            if (variable.DataType == XgtDataType.Bit)
            {
                int byteIndex = variable.Address / 8;
                int bitMask = 1 << (variable.Address % 8);
                return [(byte)((area[byteIndex] & bitMask) != 0 ? 1 : 0)];
            }

            int unitSize = XgtVariable.GetByteSize(variable.DataType);
            int byteOffset = variable.Address * unitSize;
            return area.AsSpan(byteOffset, unitSize).ToArray();
        }
    }

    private void WriteIndividualVariable(XgtVariable variable, ReadOnlySpan<byte> data)
    {
        lock (_memoryLock)
        {
            byte[] area = GetAreaBuffer(variable.Area);
            if (variable.DataType == XgtDataType.Bit)
            {
                int byteIndex = variable.Address / 8;
                byte bitMask = (byte)(1 << (variable.Address % 8));
                if (data[0] != 0) area[byteIndex] |= bitMask;
                else area[byteIndex] &= (byte)~bitMask;
                return;
            }

            int unitSize = XgtVariable.GetByteSize(variable.DataType);
            int byteOffset = variable.Address * unitSize;
            data.CopyTo(area.AsSpan(byteOffset, unitSize));
        }
    }

    private byte[] ReadAreaBytes(XgtVariable variable, int count)
    {
        lock (_memoryLock)
        {
            byte[] area = GetAreaBuffer(variable.Area);
            return area.AsSpan(variable.Address, count).ToArray();
        }
    }

    private void WriteAreaBytes(XgtVariable variable, ReadOnlySpan<byte> data)
    {
        lock (_memoryLock)
        {
            byte[] area = GetAreaBuffer(variable.Area);
            data.CopyTo(area.AsSpan(variable.Address, data.Length));
        }
    }

    private byte[] GetAreaBuffer(char area) => _memoryAreas.GetOrAdd(area, _ => new byte[65536]);

    private static byte[] BuildReadSuccessPayload(XgtDataType dataType, byte[][] blocks)
    {
        int totalSize = 10;
        for (int i = 0; i < blocks.Length; i++) totalSize += 2 + blocks[i].Length;

        byte[] rsp = new byte[totalSize];
        BinaryPrimitives.WriteUInt16LittleEndian(rsp.AsSpan(0, 2), (ushort)XgtCommand.ReadResponse);
        BinaryPrimitives.WriteUInt16LittleEndian(rsp.AsSpan(2, 2), (ushort)dataType);
        BinaryPrimitives.WriteUInt16LittleEndian(rsp.AsSpan(8, 2), (ushort)blocks.Length);

        int offset = 10;
        for (int i = 0; i < blocks.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(rsp.AsSpan(offset, 2), (ushort)blocks[i].Length);
            blocks[i].CopyTo(rsp.AsSpan(offset + 2));
            offset += 2 + blocks[i].Length;
        }
        return rsp;
    }

    private static byte[] BuildWriteSuccessPayload(XgtDataType dataType, ushort blockCount)
    {
        byte[] rsp = new byte[10];
        BinaryPrimitives.WriteUInt16LittleEndian(rsp.AsSpan(0, 2), (ushort)XgtCommand.WriteResponse);
        BinaryPrimitives.WriteUInt16LittleEndian(rsp.AsSpan(2, 2), (ushort)dataType);
        BinaryPrimitives.WriteUInt16LittleEndian(rsp.AsSpan(8, 2), blockCount);
        return rsp;
    }

    private static byte[] BuildErrorPayload(XgtCommand command, XgtDataType dataType, ushort errorStatus, ushort errorCode)
    {
        byte[] rsp = new byte[10];
        BinaryPrimitives.WriteUInt16LittleEndian(rsp.AsSpan(0, 2), (ushort)command);
        BinaryPrimitives.WriteUInt16LittleEndian(rsp.AsSpan(2, 2), (ushort)dataType);
        BinaryPrimitives.WriteUInt16LittleEndian(rsp.AsSpan(6, 2), errorStatus);
        BinaryPrimitives.WriteUInt16LittleEndian(rsp.AsSpan(8, 2), errorCode);
        return rsp;
    }
}
