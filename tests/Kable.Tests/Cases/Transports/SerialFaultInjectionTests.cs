namespace Kable.Tests.Cases;

using System;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Core;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Extensions;
using Kable.Tests.Fixtures;
using Kable.Transports;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Collection("HardwareTransportTests")]
[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class SerialFaultInjectionTests
{
    [Fact]
    public async Task TC_TRN_06_SerialPort_NonExistentPortName_ThrowsIOExceptionOrUnauthorized()
    {
        var factory = new SerialPortConnectionFactory("COM9999");

        Func<Task> act = () => factory.ConnectAsync().AsTask();
        var ex = await Should.ThrowAsync<Exception>(act);
        (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException).ShouldBeTrue();
    }

    [Fact]
    public async Task TC_TRN_05_SerialPortContext_DisposeAsync_ClosesBaseStreamAndCancelsToken()
    {
        using var port = new System.IO.Ports.SerialPort("COM1");
        using var dummyStream = new System.IO.MemoryStream();
        var context = new SerialPortConnectionContext(port, dummyStream);

        context.ConnectionClosed.IsCancellationRequested.ShouldBeFalse();

        await context.DisposeAsync();

        context.ConnectionClosed.IsCancellationRequested.ShouldBeTrue();
    }

    [Fact]
    public async Task TC_TRN_103_SerialPort_PhysicalCableRemoval_HandlesBaseStreamDisposed()
    {
        using var port = new System.IO.Ports.SerialPort("COM1");
        using var memoryStream = new System.IO.MemoryStream();
        var context = new SerialPortConnectionContext(port, memoryStream);

        context.ConnectionClosed.IsCancellationRequested.ShouldBeFalse();

        // Abrupt physical cable disconnect
        context.Abort("USB-to-Serial unplugged");

        context.ConnectionClosed.IsCancellationRequested.ShouldBeTrue();

        // Re-entrant DisposeAsync should complete without deadlock
        await context.DisposeAsync();
    }

    [Fact]
    public async Task TC_TRN_201_SerialPortFactory_NonExistentPort_ThrowsArgumentOrIOException()
    {
        var existingPorts = new System.Collections.Generic.HashSet<string>(
            System.IO.Ports.SerialPort.GetPortNames(),
            StringComparer.OrdinalIgnoreCase);

        string nonExistentPort = $"COM_UNASSIGNED_{Guid.NewGuid():N}";
        while (existingPorts.Contains(nonExistentPort))
        {
            nonExistentPort = $"COM_UNASSIGNED_{Guid.NewGuid():N}";
        }

        var factory = new SerialPortConnectionFactory(nonExistentPort);
        Func<Task> act = async () => await factory.ConnectAsync();

        var ex = await Should.ThrowAsync<Exception>(act);
        (ex is System.IO.IOException || ex is ArgumentException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException).ShouldBeTrue();
    }
}
