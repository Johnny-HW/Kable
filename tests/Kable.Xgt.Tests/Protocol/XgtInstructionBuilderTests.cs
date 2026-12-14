namespace Kable.Xgt.Tests.Protocol;

using System;
using System.Buffers.Binary;
using Common.Testing.Traits;
using Kable.Xgt.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class XgtInstructionBuilderTests
{
    [Theory]
    [InlineData("%MW100", 'M', XgtDataType.Word, 100, "%MW100", "%MB200")]
    [InlineData("%DB200", 'D', XgtDataType.Byte, 200, "%DB200", "%DB200")]
    [InlineData("%MX0", 'M', XgtDataType.Bit, 0, "%MX0", "%MB0")]
    [InlineData("%DW10", 'D', XgtDataType.Word, 10, "%DW10", "%DB20")]
    [InlineData("%MB0", 'M', XgtDataType.Byte, 0, "%MB0", "%MB0")]
    [InlineData("%dd5", 'D', XgtDataType.DWord, 5, "%DD5", "%DB20")]
    [InlineData("%mw10.3", 'M', XgtDataType.Bit, 163, "%MX163", "%MB20")]
    public void XgtVariable_ValidInput_ParsesAndFormatsDeviceStrings(
        string input,
        char expectedArea,
        XgtDataType expectedType,
        int expectedAddress,
        string expectedNormalized,
        string expectedByteDevice)
    {
        var parsed = XgtVariable.Parse(input);

        parsed.Area.ShouldBe(expectedArea);
        parsed.DataType.ShouldBe(expectedType);
        parsed.Address.ShouldBe(expectedAddress);
        parsed.ToVariableString().ShouldBe(expectedNormalized);
        parsed.ToByteDeviceString().ShouldBe(expectedByteDevice);
    }

    [Theory]
    [InlineData("")]
    [InlineData("MW100")]
    [InlineData("%QZ10")]
    [InlineData("%MW-1")]
    [InlineData("%MX0.1")]
    [InlineData("%MB0.8")]
    [InlineData("%MW10.16")]
    public void XgtVariable_InvalidInput_ThrowsArgumentException(string invalid)
    {
        Should.Throw<ArgumentException>(() => XgtVariable.Parse(invalid));
    }

    [Fact]
    public void ParseReadResponse_NonZeroErrorStatus_ThrowsXgtExceptionWithErrorCodes()
    {
        byte[] errorResponse = new byte[10];
        BinaryPrimitives.WriteUInt16LittleEndian(errorResponse.AsSpan(0, 2), (ushort)XgtCommand.ReadResponse);
        BinaryPrimitives.WriteUInt16LittleEndian(errorResponse.AsSpan(2, 2), (ushort)XgtDataType.Continuous);
        BinaryPrimitives.WriteUInt16LittleEndian(errorResponse.AsSpan(6, 2), 0xFFFF);
        BinaryPrimitives.WriteUInt16LittleEndian(errorResponse.AsSpan(8, 2), 0x0011);

        var ex = Should.Throw<XgtException>(() => XgtInstructionBuilder.ParseSingleReadResponse(errorResponse));
        ex.ErrorStatus.ShouldBe((ushort)0xFFFF);
        ex.ErrorCode.ShouldBe((ushort)0x0011);
    }

    [Fact]
    public void ParseWriteResponse_SingleByteErrorCode_ThrowsXgtException()
    {
        byte[] errorResponse = new byte[9];
        BinaryPrimitives.WriteUInt16LittleEndian(errorResponse.AsSpan(0, 2), (ushort)XgtCommand.WriteResponse);
        BinaryPrimitives.WriteUInt16LittleEndian(errorResponse.AsSpan(2, 2), (ushort)XgtDataType.Word);
        BinaryPrimitives.WriteUInt16LittleEndian(errorResponse.AsSpan(6, 2), 0xFFFF);
        errorResponse[8] = 0x24;

        var ex = Should.Throw<XgtException>(() => XgtInstructionBuilder.ParseWriteResponse(errorResponse));
        ex.ErrorStatus.ShouldBe((ushort)0xFFFF);
        ex.ErrorCode.ShouldBe((ushort)0x0024);
    }
}
