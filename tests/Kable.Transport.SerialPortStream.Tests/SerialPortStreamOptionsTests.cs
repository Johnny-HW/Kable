namespace Kable.Transport.SerialPortStream.Tests;

using System;
using System.Threading;
using FluentAssertions;
using Kable.Codecs;
using Kable.Extensions;
using Kable.Transports;
using RJCP.IO.Ports;
using Xunit;
using RjcpHandshake = RJCP.IO.Ports.Handshake;
using RjcpParity = RJCP.IO.Ports.Parity;
using RjcpStopBits = RJCP.IO.Ports.StopBits;

public sealed class SerialPortStreamOptionsTests
{
    [Fact]
    public void SerialPortStreamOptions_Defaults_HaveSafeIndustrialSettings()
    {
        var options = new SerialPortStreamOptions();

        options.PortName.Should().Be("COM1");
        options.BaudRate.Should().Be(9600);
        options.Parity.Should().Be(RjcpParity.None);
        options.DataBits.Should().Be(8);
        options.StopBits.Should().Be(RjcpStopBits.One);
        options.DtrEnable.Should().BeFalse();
        options.RtsEnable.Should().BeFalse();
        options.Handshake.Should().Be(RjcpHandshake.None);
        options.DiscardBuffersOnOpen.Should().BeTrue();
        options.ReadBufferSize.Should().BeNull();
        options.WriteBufferSize.Should().BeNull();
        options.ReadTimeout.Should().BeNull();
        options.WriteTimeout.Should().BeNull();
        options.XOnLimit.Should().BeNull();
        options.XOffLimit.Should().BeNull();
        options.ReconnectCooldown.Should().Be(TimeSpan.Zero);
        options.AbortOnSerialError.Should().BeFalse();
        options.OnSerialError.Should().BeNull();
        options.TimeProvider.Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Snapshot_InvalidPortName_ThrowsArgumentException(string portName)
    {
        var options = new SerialPortStreamOptions { PortName = portName };
        Action act = () => options.Snapshot();
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Snapshot_InvalidNumericOrTimeoutValues_ThrowsArgumentOutOfRangeException()
    {
        ((Func<SerialPortStreamOptions>)(() => new SerialPortStreamOptions { BaudRate = 0 }.Snapshot()))
            .Should().Throw<ArgumentOutOfRangeException>();
        ((Func<SerialPortStreamOptions>)(() => new SerialPortStreamOptions { DataBits = 4 }.Snapshot()))
            .Should().Throw<ArgumentOutOfRangeException>();
        ((Func<SerialPortStreamOptions>)(() => new SerialPortStreamOptions { DataBits = 9 }.Snapshot()))
            .Should().Throw<ArgumentOutOfRangeException>();
        ((Func<SerialPortStreamOptions>)(() => new SerialPortStreamOptions { ReadBufferSize = 0 }.Snapshot()))
            .Should().Throw<ArgumentOutOfRangeException>();
        ((Func<SerialPortStreamOptions>)(() => new SerialPortStreamOptions { WriteBufferSize = -1 }.Snapshot()))
            .Should().Throw<ArgumentOutOfRangeException>();
        ((Func<SerialPortStreamOptions>)(() => new SerialPortStreamOptions { ReadTimeout = -2 }.Snapshot()))
            .Should().Throw<ArgumentOutOfRangeException>();
        ((Func<SerialPortStreamOptions>)(() => new SerialPortStreamOptions { WriteTimeout = -2 }.Snapshot()))
            .Should().Throw<ArgumentOutOfRangeException>();
        ((Func<SerialPortStreamOptions>)(() => new SerialPortStreamOptions { XOnLimit = -1 }.Snapshot()))
            .Should().Throw<ArgumentOutOfRangeException>();
        ((Func<SerialPortStreamOptions>)(() => new SerialPortStreamOptions { XOffLimit = -1 }.Snapshot()))
            .Should().Throw<ArgumentOutOfRangeException>();
        ((Func<SerialPortStreamOptions>)(() => new SerialPortStreamOptions { ReconnectCooldown = TimeSpan.FromMilliseconds(-1) }.Snapshot()))
            .Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Snapshot_AllowsInfiniteTimeoutsAndZeroXOnXOffLimits()
    {
        var options = new SerialPortStreamOptions
        {
            ReadTimeout = Timeout.Infinite,
            WriteTimeout = Timeout.Infinite,
            XOnLimit = 0,
            XOffLimit = 0
        };

        var copy = options.Snapshot();
        copy.Should().NotBeSameAs(options);
        copy.ReadTimeout.Should().Be(Timeout.Infinite);
        copy.WriteTimeout.Should().Be(Timeout.Infinite);
        copy.XOnLimit.Should().Be(0);
        copy.XOffLimit.Should().Be(0);
    }

    [Fact]
    public void CreateSerialPortStream_AppliesAllSettings_AndKeepsDtrRtsDisabled()
    {
        var options = new SerialPortStreamOptions
        {
            PortName = "COM7",
            BaudRate = 115200,
            Parity = RjcpParity.Even,
            DataBits = 7,
            StopBits = RjcpStopBits.Two,
            Handshake = RjcpHandshake.XOn,
            DtrEnable = false,
            RtsEnable = false,
            ReadBufferSize = 8192,
            WriteBufferSize = 4096,
            ReadTimeout = 500,
            WriteTimeout = 750,
            XOnLimit = 1024,
            XOffLimit = 256
        };

        using var port = SerialPortStreamConnectionFactory.CreateSerialPortStream(options);
        port.PortName.Should().Be("COM7");
        port.BaudRate.Should().Be(115200);
        port.Parity.Should().Be(RjcpParity.Even);
        port.DataBits.Should().Be(7);
        port.StopBits.Should().Be(RjcpStopBits.Two);
        port.Handshake.Should().Be(RjcpHandshake.XOn);
        port.DtrEnable.Should().BeFalse();
        port.RtsEnable.Should().BeFalse();
        port.ReadBufferSize.Should().Be(8192);
        port.WriteBufferSize.Should().Be(4096);
        port.ReadTimeout.Should().Be(500);
        port.WriteTimeout.Should().Be(750);
        port.XOnLimit.Should().Be(1024);
        port.XOffLimit.Should().Be(256);
    }

    [Fact]
    public void BuilderExtensions_And_ModbusFactoryHelpers_BuildValidInstances()
    {
        var observed = new System.Collections.Generic.List<SerialError>();
        var legacy = new SerialPortOptions
        {
            PortName = "COM9",
            BaudRate = 38400,
            Parity = System.IO.Ports.Parity.Odd,
            DataBits = 8,
            StopBits = System.IO.Ports.StopBits.Two,
            Handshake = System.IO.Ports.Handshake.RequestToSend,
            DtrEnable = false,
            RtsEnable = false,
            DiscardBuffersOnOpen = false,
            ReadBufferSize = 2048,
            WriteBufferSize = 2048,
            ReconnectCooldown = TimeSpan.FromMilliseconds(250),
            AbortOnSerialError = true,
            OnSerialError = err => observed.Add((SerialError)err)
        };

        var converted = legacy.ToSerialPortStreamOptions();
        converted.PortName.Should().Be("COM9");
        converted.BaudRate.Should().Be(38400);
        converted.Parity.Should().Be(RjcpParity.Odd);
        converted.StopBits.Should().Be(RjcpStopBits.Two);
        converted.Handshake.Should().Be(RjcpHandshake.Rts);
        converted.DtrEnable.Should().BeFalse();
        converted.RtsEnable.Should().BeFalse();
        converted.DiscardBuffersOnOpen.Should().BeFalse();
        converted.ReconnectCooldown.Should().Be(TimeSpan.FromMilliseconds(250));
        converted.AbortOnSerialError.Should().BeTrue();
        converted.OnSerialError!(SerialError.RXOver);
        observed.Should().Equal(SerialError.RXOver);

        var sessionFromOptions = new KableClientBuilder<string>()
            .UseSerialPortStream(converted)
            .UseCodec(new AsciiLineCodec())
            .Build();
        sessionFromOptions.Should().NotBeNull();

        var sessionFromArgs = new KableClientBuilder<string>()
            .UseSerialPortStream("COM4", 19200, RjcpParity.Even, 8, RjcpStopBits.One)
            .UseCodec(new AsciiLineCodec())
            .Build();
        sessionFromArgs.Should().NotBeNull();

        SerialPortStreamBuilderExtensions.CreateSerialPortStreamFactory(converted)
            .Should().BeOfType<SerialPortStreamConnectionFactory>();
        SerialPortStreamBuilderExtensions.CreateSerialPortStreamFactory("COM4", 9600, System.IO.Ports.Parity.Even, 8, System.IO.Ports.StopBits.One)
            .Should().BeOfType<SerialPortStreamConnectionFactory>();
    }
}
