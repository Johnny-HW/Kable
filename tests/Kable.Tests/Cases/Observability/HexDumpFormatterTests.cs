using System;
using System.Text;
using Kable.Observability;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

namespace Kable.Tests.Cases.Observability;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class HexDumpFormatterTests
{
    [Fact]
    public void Format_ShouldGenerateValidWiresharkStyleHexDump()
    {
        byte[] sample = Encoding.ASCII.GetBytes("Hello, Kable 1.3!");
        string dump = HexDumpFormatter.Format(sample);

        dump.ShouldNotBeEmpty();
        dump.ShouldContain("0000: 48 65 6C 6C 6F");
        dump.ShouldContain("|Hello, Kable 1.3|");
    }

    [Fact]
    public void Format_WithEmptySpan_ReturnsEmpty()
    {
        string dump = HexDumpFormatter.Format(ReadOnlySpan<byte>.Empty);
        dump.ShouldBe(string.Empty);
    }

    [Fact]
    public void Format_WithMultiLineBuffer_AlignsOffsetsAndChars()
    {
        byte[] buffer = new byte[36];
        for (int i = 0; i < buffer.Length; i++)
        {
            buffer[i] = (byte)(i + 0x20); // printable ASCII range
        }

        string dump = HexDumpFormatter.Format(buffer, bytesPerLine: 16);
        string[] lines = dump.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);

        lines.Length.ShouldBe(3);
        lines[0].ShouldStartWith("0000:");
        lines[1].ShouldStartWith("0010:");
        lines[2].ShouldStartWith("0020:");
    }
}
