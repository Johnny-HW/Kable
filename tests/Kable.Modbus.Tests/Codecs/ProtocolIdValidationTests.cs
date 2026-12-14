namespace Kable.Modbus.Tests.Codecs;

using System.Buffers;
using Common.Testing.Traits;
using Kable.Exceptions;
using Kable.Modbus.Codecs;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ProtocolIdValidationTests
{
    [Fact]
    public void TryDecode_InvalidProtocolId_ThrowsProtocolViolationException()
    {
        var sequence = new ReadOnlySequence<byte>(new byte[] { 0, 1, 0, 1, 0, 2, 1, 3 });
        Should.Throw<ProtocolViolationException>(() => new ModbusTcpCodec().TryDecode(ref sequence, out _));
    }
}
