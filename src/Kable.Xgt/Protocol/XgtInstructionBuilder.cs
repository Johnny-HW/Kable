namespace Kable.Xgt.Protocol;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

/// <summary>
/// Builds and parses LS ELECTRIC XGT FEnet application instruction payloads
/// for Individual and Continuous Read/Write operations.
/// </summary>
public static class XgtInstructionBuilder
{
    public static byte[] BuildReadIndividualRequest(IReadOnlyList<string> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        if (variables.Count == 0 || variables.Count > XgtProtocolConstants.MaxIndividualBlocks)
        {
            throw new ArgumentOutOfRangeException(
                nameof(variables),
                $"Individual read requires 1..{XgtProtocolConstants.MaxIndividualBlocks} variables.");
        }

        var parsed = new XgtVariable[variables.Count];
        XgtDataType commonType = default;
        int bodySize = 8;

        for (int i = 0; i < variables.Count; i++)
        {
            parsed[i] = XgtVariable.Parse(variables[i]);
            if (i == 0)
            {
                commonType = parsed[i].DataType;
            }
            else if (parsed[i].DataType != commonType)
            {
                throw new ArgumentException(
                    $"All variables in a single Individual Read must share the same data type (expected {commonType}, got {parsed[i].DataType}).",
                    nameof(variables));
            }

            string normalized = parsed[i].ToVariableString();
            bodySize += 2 + Encoding.ASCII.GetByteCount(normalized);
        }

        byte[] buffer = new byte[bodySize];
        WriteInstructionHeader(buffer, XgtCommand.ReadRequest, commonType, (ushort)variables.Count);

        int offset = 8;
        for (int i = 0; i < parsed.Length; i++)
        {
            offset = WriteVariableName(buffer, offset, parsed[i].ToVariableString());
        }

        return buffer;
    }

    public static byte[] BuildReadContinuousRequest(string variable, ushort byteCount)
    {
        if (byteCount == 0 || byteCount > XgtProtocolConstants.MaxContinuousBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(byteCount),
                $"Continuous read byte count must be 1..{XgtProtocolConstants.MaxContinuousBytes}.");
        }

        string byteDevice = XgtVariable.Parse(variable).ToByteDeviceString();
        int nameLen = Encoding.ASCII.GetByteCount(byteDevice);
        byte[] buffer = new byte[8 + 2 + nameLen + 2];

        WriteInstructionHeader(buffer, XgtCommand.ReadRequest, XgtDataType.Continuous, blockCount: 1);
        int offset = WriteVariableName(buffer, 8, byteDevice);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(offset, 2), byteCount);
        return buffer;
    }

    public static byte[] BuildWriteIndividualRequest(string variable, ReadOnlySpan<byte> data)
    {
        var parsed = XgtVariable.Parse(variable);
        int expectedBytes = XgtVariable.GetByteSize(parsed.DataType);
        if (data.Length != expectedBytes)
        {
            throw new ArgumentException(
                $"Variable '{parsed.ToVariableString()}' ({parsed.DataType}) requires {expectedBytes} byte(s), got {data.Length}.",
                nameof(data));
        }

        string normalized = parsed.ToVariableString();
        int nameLen = Encoding.ASCII.GetByteCount(normalized);
        byte[] buffer = new byte[8 + 2 + nameLen + 2 + data.Length];

        WriteInstructionHeader(buffer, XgtCommand.WriteRequest, parsed.DataType, blockCount: 1);
        int offset = WriteVariableName(buffer, 8, normalized);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(offset, 2), (ushort)data.Length);
        data.CopyTo(buffer.AsSpan(offset + 2));
        return buffer;
    }

    public static byte[] BuildWriteIndividualRequest(IReadOnlyList<(string Variable, ReadOnlyMemory<byte> Data)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0 || items.Count > XgtProtocolConstants.MaxIndividualBlocks)
        {
            throw new ArgumentOutOfRangeException(
                nameof(items),
                $"Individual write requires 1..{XgtProtocolConstants.MaxIndividualBlocks} items.");
        }

        var parsed = new XgtVariable[items.Count];
        XgtDataType commonType = default;
        int bodySize = 8;

        for (int i = 0; i < items.Count; i++)
        {
            parsed[i] = XgtVariable.Parse(items[i].Variable);
            if (i == 0)
            {
                commonType = parsed[i].DataType;
            }
            else if (parsed[i].DataType != commonType)
            {
                throw new ArgumentException(
                    $"All variables in a single Individual Write must share the same data type (expected {commonType}, got {parsed[i].DataType}).",
                    nameof(items));
            }

            int expectedBytes = XgtVariable.GetByteSize(parsed[i].DataType);
            if (items[i].Data.Length != expectedBytes)
            {
                throw new ArgumentException(
                    $"Variable '{parsed[i].ToVariableString()}' ({parsed[i].DataType}) requires {expectedBytes} byte(s), got {items[i].Data.Length}.",
                    nameof(items));
            }

            string normalized = parsed[i].ToVariableString();
            bodySize += 2 + Encoding.ASCII.GetByteCount(normalized) + 2 + items[i].Data.Length;
        }

        byte[] buffer = new byte[bodySize];
        WriteInstructionHeader(buffer, XgtCommand.WriteRequest, commonType, (ushort)items.Count);

        int offset = 8;
        for (int i = 0; i < items.Count; i++)
        {
            offset = WriteVariableName(buffer, offset, parsed[i].ToVariableString());
            ReadOnlySpan<byte> data = items[i].Data.Span;
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(offset, 2), (ushort)data.Length);
            data.CopyTo(buffer.AsSpan(offset + 2));
            offset += 2 + data.Length;
        }

        return buffer;
    }

    public static byte[] BuildWriteContinuousRequest(string variable, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || data.Length > XgtProtocolConstants.MaxContinuousBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(data),
                $"Continuous write data length must be 1..{XgtProtocolConstants.MaxContinuousBytes} bytes.");
        }

        string byteDevice = XgtVariable.Parse(variable).ToByteDeviceString();
        int nameLen = Encoding.ASCII.GetByteCount(byteDevice);
        byte[] buffer = new byte[8 + 2 + nameLen + 2 + data.Length];

        WriteInstructionHeader(buffer, XgtCommand.WriteRequest, XgtDataType.Continuous, blockCount: 1);
        int offset = WriteVariableName(buffer, 8, byteDevice);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(offset, 2), (ushort)data.Length);
        data.CopyTo(buffer.AsSpan(offset + 2));
        return buffer;
    }

    public static byte[][] ParseReadResponse(ReadOnlySpan<byte> payload, XgtDataType? expectedDataType = null)
    {
        ValidateResponseHeader(payload, XgtCommand.ReadResponse, expectedDataType);

        if (payload.Length < 10)
        {
            throw new XgtException("XGT read response is truncated before block count.");
        }

        ushort blockCount = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2));
        var blocks = new byte[blockCount][];
        int offset = 10;

        for (int i = 0; i < blockCount; i++)
        {
            if (offset + 2 > payload.Length)
            {
                throw new XgtException($"XGT read response block {i} is truncated before data length.");
            }

            ushort dataLength = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(offset, 2));
            offset += 2;

            if (offset + dataLength > payload.Length)
            {
                throw new XgtException($"XGT read response block {i} data length ({dataLength}) exceeds payload bounds.");
            }

            blocks[i] = payload.Slice(offset, dataLength).ToArray();
            offset += dataLength;
        }

        return blocks;
    }

    public static byte[] ParseSingleReadResponse(ReadOnlySpan<byte> payload, XgtDataType? expectedDataType = null)
    {
        byte[][] blocks = ParseReadResponse(payload, expectedDataType);
        if (blocks.Length == 0)
        {
            throw new XgtException("XGT read response returned zero data blocks.");
        }

        return blocks[0];
    }

    public static ushort ParseWriteResponse(ReadOnlySpan<byte> payload, XgtDataType? expectedDataType = null)
    {
        ValidateResponseHeader(payload, XgtCommand.WriteResponse, expectedDataType);
        return payload.Length >= 10
            ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2))
            : (ushort)0;
    }

    public static void ValidateResponseHeader(
        ReadOnlySpan<byte> payload,
        XgtCommand expectedCommand,
        XgtDataType? expectedDataType = null)
    {
        if (payload.Length < 8)
        {
            throw new XgtException($"XGT response payload is too short ({payload.Length} bytes, minimum 8).");
        }

        var command = (XgtCommand)BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0, 2));
        if (command != expectedCommand)
        {
            throw new XgtException($"Unexpected XGT response command 0x{(ushort)command:X4}; expected 0x{(ushort)expectedCommand:X4}.");
        }

        var dataType = (XgtDataType)BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(2, 2));
        if (expectedDataType.HasValue && dataType != expectedDataType.Value)
        {
            throw new XgtException($"Unexpected XGT response data type 0x{(ushort)dataType:X4}; expected 0x{(ushort)expectedDataType.Value:X4}.");
        }

        ushort errorStatus = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2));
        if (errorStatus != 0)
        {
            ushort errorCode = payload.Length >= 10
                ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2))
                : payload.Length == 9
                    ? payload[8]
                    : (ushort)0;

            throw new XgtException(
                $"XGT PLC returned error status 0x{errorStatus:X4} (errorCode=0x{errorCode:X4}).",
                errorStatus,
                errorCode);
        }
    }

    private static void WriteInstructionHeader(byte[] buffer, XgtCommand command, XgtDataType dataType, ushort blockCount)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(0, 2), (ushort)command);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(2, 2), (ushort)dataType);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6, 2), blockCount);
    }

    private static int WriteVariableName(byte[] buffer, int offset, string variable)
    {
        int nameLen = Encoding.ASCII.GetByteCount(variable);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(offset, 2), (ushort)nameLen);
        Encoding.ASCII.GetBytes(variable, buffer.AsSpan(offset + 2, nameLen));
        return offset + 2 + nameLen;
    }
}
