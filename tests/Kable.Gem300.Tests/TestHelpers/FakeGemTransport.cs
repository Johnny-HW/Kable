namespace Kable.Gem300.Tests.TestHelpers;

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

internal sealed class FakeGemTransport : IGemTransport
{
    public FakeGemTransport(ushort deviceId = 1) => DeviceId = deviceId;

    public bool IsSelected { get; private set; } = true;
    public ushort DeviceId { get; }

    public ConcurrentQueue<(byte Stream, byte Function, SecsItem? Body, bool ReplyExpected)> SentPrimaries { get; } = new();
    public ConcurrentQueue<(HsmsMessage Primary, SecsItem? Body)> Replies { get; } = new();
    public ConcurrentQueue<(HsmsMessage Offending, byte Function)> S9Errors { get; } = new();

    public event EventHandler<HsmsMessage>? PrimaryMessageReceived;
    public event EventHandler<bool>? SelectedChanged;

    public void RaisePrimaryMessage(HsmsMessage message) => PrimaryMessageReceived?.Invoke(this, message);

    public Task StartAsync(CancellationToken ct = default)
    {
        IsSelected = true;
        SelectedChanged?.Invoke(this, true);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        IsSelected = false;
        SelectedChanged?.Invoke(this, false);
        return Task.CompletedTask;
    }

    public Task<HsmsMessage?> SendPrimaryAsync(
        byte stream,
        byte function,
        SecsItem? body = null,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        SentPrimaries.Enqueue((stream, function, body, replyExpected));
        var ack = HsmsMessage.CreateData(DeviceId, stream, (byte)(function + 1), false, 1, SecsItem.B(0));
        return Task.FromResult<HsmsMessage?>(ack);
    }

    public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default)
    {
        Replies.Enqueue((primary, body));
        return Task.CompletedTask;
    }

    public Task SendS9ErrorAsync(HsmsMessage offending, byte s9Function, CancellationToken ct = default)
    {
        S9Errors.Enqueue((offending, s9Function));
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
