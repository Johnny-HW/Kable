namespace Kable.Tests.Cases.Configuration;

using System;
using System.IO.Ports;
using Common.Testing.Traits;
using Kable.Codecs;
using Kable.Configuration;
using Kable.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class KableDeviceOptionsTests
{
    [Theory]
    [InlineData("Tcp", "ALIGNER_01")]
    [InlineData("Serial", "ROBOT_01")]
    [InlineData("NamedPipe", "IPC_01")]
    [InlineData("Simulator", "SIM_01")]
    public void UseOptions_WithSupportedTransport_BuildsSessionSuccessfully(string transport, string deviceId)
    {
        var options = new KableDeviceOptions
        {
            DeviceId = deviceId,
            Transport = transport,
            Host = "192.168.1.50",
            Port = 8080,
            TimeoutMs = 5000,
            PortName = "COM4",
            BaudRate = 115200,
            Parity = "Even",
            DataBits = 7,
            StopBits = "Two",
            PipeName = "test_efem_pipe"
        };

        if (transport == "Serial")
        {
            options.GetParity().ShouldBe(Parity.Even);
            options.GetStopBits().ShouldBe(StopBits.Two);
        }

        var session = new KableClientBuilder<string>()
            .UseOptions(options)
            .UseCodec(new AsciiLineCodec())
            .Build();

        session.ShouldNotBeNull();
    }

    [Fact]
    public void UseOptions_WithInvalidTransport_ThrowsNotSupportedException()
    {
        var options = new KableDeviceOptions
        {
            Transport = "UnknownTransport"
        };

        Should.Throw<NotSupportedException>(() =>
        {
            new KableClientBuilder<string>()
                .UseOptions(options)
                .UseCodec(new AsciiLineCodec())
                .Build();
        });
    }

    [Fact]
    public async Task AddKableSession_WithOptions_RegistersInServiceCollection()
    {
        var services = new ServiceCollection();
        services.AddKable();

        var options = new KableDeviceOptions
        {
            DeviceId = "DI_DEVICE",
            Transport = "Simulator"
        };

        services.AddKableSession<string>(options, sp => new AsciiLineCodec());

        await using var sp = services.BuildServiceProvider();
        var session = sp.GetService<Kable.Engine.IDeviceSession<string>>();

        session.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("1")]
    [InlineData("999")]
    [InlineData("-1")]
    [InlineData("1,2")]
    [InlineData("Tcp,SerialPort")]
    [InlineData("Unknown")]
    [InlineData("")]
    [InlineData("   ")]
    public void TransportKindParser_NumericOrUndefinedInputs_ReturnUnknown(string input)
    {
        KableTransportKindParser.Parse(input).ShouldBe(KableTransportKind.Unknown);
    }

    [Theory]
    [InlineData("tcp", KableTransportKind.Tcp)]
    [InlineData("socket", KableTransportKind.Tcp)]
    [InlineData("rs485", KableTransportKind.SerialPort)]
    [InlineData("ipc", KableTransportKind.NamedPipe)]
    [InlineData("mock", KableTransportKind.Simulator)]
    public void TransportKindParser_KnownAliases_MapToExpectedKind(string input, KableTransportKind expected)
    {
        KableTransportKindParser.Parse(input).ShouldBe(expected);
    }

    [Fact]
    public void PublicOptionRecords_RemainInheritable_ForMinorCompatibility()
    {
        typeof(KableDeviceOptions).IsSealed.ShouldBeFalse();
        typeof(Kable.Core.Security.ConcurrencyOptions).IsSealed.ShouldBeFalse();
        typeof(Kable.Core.Security.LaunchGuardOptions).IsSealed.ShouldBeFalse();
        typeof(Kable.Core.Security.SecurityTransportOptions).IsSealed.ShouldBeFalse();
    }
}
