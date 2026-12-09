namespace Kable.Tests.Cases.Engine.Lifecycle;

using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Channels;
using Kable.Engine;
using Kable.Engine.Profiles;
using Kable.Observability;
using Kable.Simple;
using Xunit;

public sealed class AsyncDisposableContractTests
{
    [Theory]
    [InlineData(typeof(IDeviceSession<string>))]
    [InlineData(typeof(KableSession<string>))]
    [InlineData(typeof(IKableSimpleClient))]
    [InlineData(typeof(IKableModbusChannel))]
    [InlineData(typeof(KableModbusDeviceChannel))]
    public void V2Contracts_ImplementAsyncDisposableOnly_WithoutSyncDispose(Type contractType)
    {
        typeof(IAsyncDisposable).IsAssignableFrom(contractType).Should().BeTrue();
        typeof(IDisposable).IsAssignableFrom(contractType).Should().BeFalse();
        contractType.GetMethod("Dispose", BindingFlags.Public | BindingFlags.Instance).Should().BeNull();
    }

    [Theory]
    [InlineData(typeof(IKableModbusChannel))]
    [InlineData(typeof(KableModbusDeviceChannel))]
    public void ModbusChannelContracts_DoNotExposeSyncOpenOrClose(Type channelType)
    {
        channelType.GetMethod("Open", BindingFlags.Public | BindingFlags.Instance).Should().BeNull();
        channelType.GetMethod("Close", BindingFlags.Public | BindingFlags.Instance).Should().BeNull();
    }

    [Fact]
    public async Task ProfileClient_SyncDispose_TriggersAsyncClientDisposalWithoutBlocking()
    {
        var simpleClient = new TrackingSimpleClient();
        using var profileClient = new StringKableProfileClientImpl(simpleClient, new KableProfileConfig(), null);

        profileClient.Dispose();

        await simpleClient.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    private sealed class TrackingSimpleClient : IKableSimpleClient
    {
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsConnected => true;
        public CommHealthMetrics HealthMetrics => CommHealthMetrics.Empty;
        public event Action<string>? LineReceived { add { } remove { } }
        public event Action<Exception>? ErrorOccurred { add { } remove { } }
        public event Action<Exception?>? Disconnected { add { } remove { } }
        public ValueTask SendLineAsync(string command, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask<string> QueryAsync(string command, TimeSpan? timeout = null, CancellationToken ct = default) => new("OK");
        public ValueTask DisposeAsync()
        {
            Disposed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }
}
