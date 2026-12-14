namespace Kable.Tests.Cases.Codecs;

using System.Buffers;
using Common.Testing.Traits;
using Kable.Codecs;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ModbusRtuFragmentRegressionTests
{
    [Fact]
    public void TryDecode_DiagnosticsFrame_SurvivesEveryFragmentBoundary()
    {
        var codec = new ModbusRtuCodec();
        var writer = new ArrayBufferWriter<byte>();
        codec.Encode(new byte[] { 1, 8, 0, 0, 0x12, 0x34 }, writer);
        for (int i = 1; i < writer.WrittenCount; i++)
        {
            var partial = new ReadOnlySequence<byte>(writer.WrittenMemory.Slice(0, i));
            codec.TryDecode(ref partial, out _).ShouldBeFalse();
            partial.Length.ShouldBe(i);
        }
        var full = new ReadOnlySequence<byte>(writer.WrittenMemory);
        codec.TryDecode(ref full, out _).ShouldBeTrue();
        full.IsEmpty.ShouldBeTrue();
    }
}
