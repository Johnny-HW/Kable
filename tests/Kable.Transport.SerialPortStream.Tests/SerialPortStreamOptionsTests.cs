namespace Kable.Transport.SerialPortStream.Tests;

using System;
using System.Threading;
using Common.Testing.Traits;
using Kable.Codecs;
using Kable.Extensions;
using Kable.Transports;
using RJCP.IO.Ports;
using Shouldly;
using Xunit;
using RjcpHandshake = RJCP.IO.Ports.Handshake;
using RjcpParity = RJCP.IO.Ports.Parity;
using RjcpStopBits = RJCP.IO.Ports.StopBits;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class SerialPortStreamOptionsTests
{
    [Fact]
    public void SerialPortStreamOptions_Defaults_HaveSafeIndustrialSettings()
    {
        var options = new SerialPortStreamOptions();

        options.PortName.ShouldBe("COM1");
        options.BaudRate.ShouldBe(9600);
        options.Parity.ShouldBe(RjcpParity.None);
        options.DataBits.ShouldBe(8);
        options.StopBits.ShouldBe(RjcpStopBits.One);
        options.DtrEnable.ShouldBeFalse();
        options.RtsEnable.ShouldBeFalse();
        options.Handshake.ShouldBe(RjcpHandshake.None);
        options.DiscardBuffersOnOpen.ShouldBeTrue();
        options.ReadBufferSize.ShouldBeNull();
        options.WriteBufferSize.ShouldBeNull();
        options.ReadTimeout.ShouldBeNull();
        options.WriteTimeout.ShouldBeNull();
        options.XOnLimit.ShouldBeNull();
        options.XOffLimit.ShouldBeNull();
        options.ReconnectCooldown.ShouldBe(TimeSpan.Zero);
        options.AbortOnSerialError.ShouldBeFalse();
        options.OnSerialError.ShouldBeNull();
        options.TimeProvider.ShouldBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Snapshot_InvalidPortName_ThrowsArgumentException(string portName)
    {
        var options = new SerialPortStreamOptions { PortName = portName };
        Should.Throw<ArgumentException>(() => options.Snapshot());
    }

    [Fact]
    public void Snapshot_InvalidNumericOrTimeoutValues_ThrowsArgumentOutOfRangeException()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => new SerialPortStreamOptions { BaudRate = 0 }.Snapshot());
        Should.Throw<ArgumentOutOfRangeException>(() => new SerialPortStreamOptions { DataBits = 4 }.Snapshot());
        Should.Throw<ArgumentOutOfRangeException>(() => new SerialPortStreamOptions { DataBits = 9 }.Snapshot());
        Should.Throw<ArgumentOutOfRangeException>(() => new SerialPortStreamOptions { ReadBufferSize = 0 }.Snapshot());
        Should.Throw<ArgumentOutOfRangeException>(() => new SerialPortStreamOptions { WriteBufferSize = -1 }.Snapshot());
        Should.Throw<ArgumentOutOfRangeException>(() => new SerialPortStreamOptions { ReadTimeout = -2 }.Snapshot());
        Should.Throw<ArgumentOutOfRangeException>(() => new SerialPortStreamOptions { WriteTimeout = -2 }.Snapshot());
        Should.Throw<ArgumentOutOfRangeException>(() => new SerialPortStreamOptions { XOnLimit = -1 }.Snapshot());
        Should.Throw<ArgumentOutOfRangeException>(() => new SerialPortStreamOptions { XOffLimit = -1 }.Snapshot());
        Should.Throw<ArgumentOutOfRangeException>(() => new SerialPortStreamOptions { ReconnectCooldown = TimeSpan.FromMilliseconds(-1) }.Snapshot());
    }

    [Fact]
    public void Snapshot_InfiniteTimeoutsAndZeroXOnXOffLimits_AreAllowed()
    {
        var options = new SerialPortStreamOptions
        {
            ReadTimeout = Timeout.Infinite,
            WriteTimeout = Timeout.Infinite,
            XOnLimit = 0,
            XOffLimit = 0
        };

        var copy = options.Snapshot();
        copy.ShouldNotBeSameAs(options);
        copy.ReadTimeout.ShouldBe(Timeout.Infinite);
        copy.WriteTimeout.ShouldBe(Timeout.Infinite);
        copy.XOnLimit.ShouldBe(0);
        copy.XOffLimit.ShouldBe(0);
    }

    [Fact]
    public void CreateSerialPortStream_ValidOptions_AppliesAllSettingsAndKeepsDtrRtsDisabled()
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
        port.PortName.ShouldBe("COM7");
        port.BaudRate.ShouldBe(115200);
        port.Parity.ShouldBe(RjcpParity.Even);
        port.DataBits.ShouldBe(7);
        port.StopBits.ShouldBe(RjcpStopBits.Two);
        port.Handshake.ShouldBe(RjcpHandshake.XOn);
        port.DtrEnable.ShouldBeFalse();
        port.RtsEnable.ShouldBeFalse();
        port.ReadBufferSize.ShouldBe(8192);
        port.WriteBufferSize.ShouldBe(4096);
        port.ReadTimeout.ShouldBe(500);
        port.WriteTimeout.ShouldBe(750);
        port.XOnLimit.ShouldBe(1024);
        port.XOffLimit.ShouldBe(256);
    }

    [Fact]
    public void BuilderExtensions_AndModbusFactoryHelpers_BuildValidInstances()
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
        converted.PortName.ShouldBe("COM9");
        converted.BaudRate.ShouldBe(38400);
        converted.Parity.ShouldBe(RjcpParity.Odd);
        converted.StopBits.ShouldBe(RjcpStopBits.Two);
        converted.Handshake.ShouldBe(RjcpHandshake.Rts);
        converted.DtrEnable.ShouldBeFalse();
        converted.RtsEnable.ShouldBeFalse();
        converted.DiscardBuffersOnOpen.ShouldBeFalse();
        converted.ReconnectCooldown.ShouldBe(TimeSpan.FromMilliseconds(250));
        converted.AbortOnSerialError.ShouldBeTrue();
        converted.OnSerialError!(SerialError.RXOver);
        observed.ShouldBe([SerialError.RXOver]);

        var sessionFromOptions = new KableClientBuilder<string>()
            .UseSerialPortStream(converted)
            .UseCodec(new AsciiLineCodec())
            .Build();
        sessionFromOptions.ShouldNotBeNull();

        var sessionFromArgs = new KableClientBuilder<string>()
            .UseSerialPortStream("COM4", 19200, RjcpParity.Even, 8, RjcpStopBits.One)
            .UseCodec(new AsciiLineCodec())
            .Build();
        sessionFromArgs.ShouldNotBeNull();

        SerialPortStreamBuilderExtensions.CreateSerialPortStreamFactory(converted)
            .ShouldBeOfType<SerialPortStreamConnectionFactory>();
        SerialPortStreamBuilderExtensions.CreateSerialPortStreamFactory("COM4", 9600, System.IO.Ports.Parity.Even, 8, System.IO.Ports.StopBits.One)
            .ShouldBeOfType<SerialPortStreamConnectionFactory>();
    }
}
