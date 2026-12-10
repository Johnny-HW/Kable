namespace Kable.Gem.Tests.Spooling;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Spooling;
using Kable.Gem.States;
using Kable.Hsms.Secs2;
using Xunit;

public sealed class GemSpoolAsyncTransmitTests
{
    [Fact]
    public async Task S6F23_ReturnsRsdaOkImmediately_BeforeSenderCompletes_AndConcurrentReturnsRsdaBusy()
    {
        await using var store = new InMemoryGemSpoolStore();
        var sm = new GemStateMachine();
        await using var manager = new GemSpoolManager(store, sm);
        manager.HandleS2F43(SecsItem.L(SecsItem.L(SecsItem.U1(6), SecsItem.L(SecsItem.U1(11)))));

        await manager.EnqueueSpoolMessageAsync(6, 11, new byte[] { 0x01 });
        await manager.EnqueueSpoolMessageAsync(6, 11, new byte[] { 0x02 });

        var enteredSender = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSender = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new List<byte>();

        SecsItem firstReply = await manager.HandleS6F23Async(
            SecsItem.U1(0),
            async (rec, ct) =>
            {
                enteredSender.TrySetResult();
                await releaseSender.Task.WaitAsync(ct);
                sent.Add(rec.Body.Span[0]);
                return true;
            });

        // S6F24 must return RsdaOk immediately while the background sender is still gated
        Assert.Equal(GemSpoolManager.RsdaOk, firstReply.GetBytes()[0]);
        Assert.Equal(GemSpoolState.Transmit, sm.SpoolState);
        Assert.False(manager.ActiveTransmitTask.IsCompleted);

        await enteredSender.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(sent);

        SecsItem secondReply = await manager.HandleS6F23Async(SecsItem.U1(0), (_, _) => Task.FromResult(true));
        Assert.Equal(GemSpoolManager.RsdaBusy, secondReply.GetBytes()[0]);

        releaseSender.SetResult();
        await manager.WaitForTransmitIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new byte[] { 0x01, 0x02 }, sent);
        Assert.Equal(GemSpoolState.Inactive, sm.SpoolState);
        Assert.Equal(0, (await store.GetStatsAsync()).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task S6F23_CancelOrDispose_StopsBackgroundFlushCleanly(bool disposeManager)
    {
        await using var store = new InMemoryGemSpoolStore();
        var sm = new GemStateMachine();
        var errors = new List<Exception>();
        var manager = new GemSpoolManager(store, sm, onTransmitError: ex => errors.Add(ex));
        manager.HandleS2F43(SecsItem.L(SecsItem.L(SecsItem.U1(6), SecsItem.L(SecsItem.U1(11)))));
        await manager.EnqueueSpoolMessageAsync(6, 11, new byte[] { 0x99 });

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var neverCompletes = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        SecsItem reply = await manager.HandleS6F23Async(
            SecsItem.U1(0),
            async (_, ct) =>
            {
                entered.TrySetResult();
                await neverCompletes.Task.WaitAsync(ct);
                return true;
            });

        Assert.Equal(GemSpoolManager.RsdaOk, reply.GetBytes()[0]);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        if (disposeManager)
        {
            await manager.DisposeAsync();
        }
        else
        {
            manager.CancelActiveTransmit();
            await manager.WaitForTransmitIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await manager.DisposeAsync();
        }

        Assert.Empty(errors);
        Assert.Equal(GemSpoolState.Active, sm.SpoolState);
        Assert.Equal(1, (await store.GetStatsAsync()).Count);
    }

    [Fact]
    public async Task S6F23_BackgroundSenderException_InvokesErrorHookAndReleasesBusyFlag()
    {
        await using var store = new InMemoryGemSpoolStore();
        var sm = new GemStateMachine();
        var errorTcs = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var manager = new GemSpoolManager(store, sm, onTransmitError: ex => errorTcs.TrySetResult(ex));
        manager.HandleS2F43(SecsItem.L(SecsItem.L(SecsItem.U1(6), SecsItem.L(SecsItem.U1(11)))));
        await manager.EnqueueSpoolMessageAsync(6, 11, new byte[] { 0x55 });

        SecsItem reply = await manager.HandleS6F23Async(
            SecsItem.U1(0),
            (_, _) => throw new InvalidOperationException("Simulated transport send fault."));

        Assert.Equal(GemSpoolManager.RsdaOk, reply.GetBytes()[0]);
        await manager.WaitForTransmitIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Exception captured = await errorTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsType<InvalidOperationException>(captured);
        Assert.Equal(GemSpoolState.Active, sm.SpoolState);

        // Busy flag must be released so a subsequent S6F23 succeeds
        SecsItem retryReply = await manager.HandleS6F23Async(SecsItem.U1(0), (_, _) => Task.FromResult(true));
        Assert.Equal(GemSpoolManager.RsdaOk, retryReply.GetBytes()[0]);
        await manager.WaitForTransmitIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(GemSpoolState.Inactive, sm.SpoolState);
    }
}
