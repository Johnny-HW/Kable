namespace Kable.Tests.Cases.Engine.Lifecycle;

using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Engine.Profiles;
using Kable.Observability;
using Kable.Simple;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class AsyncDisposableContractTests
{
    [Theory]
    [InlineData(typeof(IDeviceSession<string>))]
    [InlineData(typeof(KableSession<string>))]
    [InlineData(typeof(IKableSimpleClient))]
    [InlineData(typeof(IKableProfileClient))]
    [InlineData(typeof(IKableProfileClient<DayOfWeek, DayOfWeek>))]
    [InlineData(typeof(StringKableProfileClientImpl))]
    [InlineData(typeof(GenericKableProfileClientImpl<DayOfWeek, DayOfWeek>))]
    public void V2Contracts_ImplementAsyncDisposableOnly_WithoutSyncDispose(Type contractType)
    {
        typeof(IAsyncDisposable).IsAssignableFrom(contractType).ShouldBeTrue();
        typeof(IDisposable).IsAssignableFrom(contractType).ShouldBeFalse();
        contractType.GetMethod("Dispose", BindingFlags.Public | BindingFlags.Instance).ShouldBeNull();
    }

    [Fact]
    public async Task ProfileClient_DisposeAsync_DisposesUnderlyingSimpleClient()
    {
        var simpleClient = new TrackingSimpleClient();
        await using var profileClient = new StringKableProfileClientImpl(simpleClient, new KableProfileConfig(), null);

        await profileClient.DisposeAsync();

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
