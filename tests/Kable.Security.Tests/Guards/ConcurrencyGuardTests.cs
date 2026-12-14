namespace Kable.Security.Tests.Guards;

using System;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Core.Security;
using Kable.Security.Guards;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ConcurrencyGuardTests
{
    [Fact]
    public async Task TryAcquireAsync_WhenNotBusy_SucceedsAndReleasesCleanly()
    {
        await using var guard = new SingleFlightConcurrencyGuard(new ConcurrencyOptions
        {
            Mode = BusyHandlingMode.RejectImmediately
        });

        const string deviceKey = "PLC_DEV_01";
        guard.IsBusy(deviceKey).ShouldBeFalse();

        var handle = await guard.TryAcquireAsync(deviceKey);
        handle.ShouldNotBeNull();
        guard.IsBusy(deviceKey).ShouldBeTrue();

        await handle.DisposeAsync();
        guard.IsBusy(deviceKey).ShouldBeFalse();
    }

    [Fact]
    public async Task TryAcquireAsync_RejectImmediately_ReturnsNullOnConcurrentAccess()
    {
        await using var guard = new SingleFlightConcurrencyGuard(new ConcurrencyOptions
        {
            Mode = BusyHandlingMode.RejectImmediately
        });

        const string deviceKey = "PLC_DEV_02";

        var firstHandle = await guard.TryAcquireAsync(deviceKey);
        firstHandle.ShouldNotBeNull();

        // 두 번째 요청은 즉시 거부(null)되어야 함
        var secondHandle = await guard.TryAcquireAsync(deviceKey);
        secondHandle.ShouldBeNull();

        // 첫 번째 작업 해제 후에는 재획득 가능
        await firstHandle.DisposeAsync();
        var thirdHandle = await guard.TryAcquireAsync(deviceKey);
        thirdHandle.ShouldNotBeNull();
        await thirdHandle.DisposeAsync();
    }

    [Fact]
    public async Task AcquireAsync_RejectImmediately_ThrowsDeviceBusyException()
    {
        await using var guard = new SingleFlightConcurrencyGuard(new ConcurrencyOptions
        {
            Mode = BusyHandlingMode.RejectImmediately
        });

        const string deviceKey = "PLC_DEV_03";

        var handle = await guard.AcquireAsync(deviceKey);
        handle.ShouldNotBeNull();

        var ex = await Should.ThrowAsync<DeviceBusyException>(async () =>
        {
            await guard.AcquireAsync(deviceKey);
        });

        ex.ResourceKey.ShouldBe(deviceKey);
        await handle.DisposeAsync();
    }

    [Fact]
    public async Task TryAcquireAsync_EnqueueFifo_ExecutesSequentially()
    {
        await using var guard = new SingleFlightConcurrencyGuard(new ConcurrencyOptions
        {
            Mode = BusyHandlingMode.EnqueueFifo,
            MaxQueueCapacity = 10,
            LockAcquisitionTimeout = TimeSpan.FromSeconds(3)
        });

        const string deviceKey = "ROBOT_ARM_01";
        var firstHandle = await guard.AcquireAsync(deviceKey);

        var secondTask = guard.AcquireAsync(deviceKey).AsTask();
        secondTask.IsCompleted.ShouldBeFalse();

        // 첫 번째 핸들 해제
        await firstHandle.DisposeAsync();

        // 두 번째 작업이 진입 완료되는지 확인
        var secondHandle = await secondTask;
        secondHandle.ShouldNotBeNull();
        await secondHandle.DisposeAsync();
        guard.IsBusy(deviceKey).ShouldBeFalse();
    }

    [Fact]
    public async Task TryAcquireAsync_EnqueueFifo_RejectsWhenQueueExceeded()
    {
        await using var guard = new SingleFlightConcurrencyGuard(new ConcurrencyOptions
        {
            Mode = BusyHandlingMode.EnqueueFifo,
            MaxQueueCapacity = 1, // 대기열 1명만 허용
            LockAcquisitionTimeout = TimeSpan.FromSeconds(2)
        });

        const string deviceKey = "ROBOT_ARM_02";
        var first = await guard.AcquireAsync(deviceKey);

        var waitTask = guard.AcquireAsync(deviceKey).AsTask();
        waitTask.IsCompleted.ShouldBeFalse();

        // 대기열 용량(1) 초과 시도시 즉시 null 거부
        var third = await guard.TryAcquireAsync(deviceKey);
        third.ShouldBeNull();

        await first.DisposeAsync();
        var second = await waitTask;
        await second.DisposeAsync();
    }

    [Fact]
    public async Task ConcurrencyGuard_WhenDisabled_AllowsConcurrentPassThrough()
    {
        await using var guard = new SingleFlightConcurrencyGuard(new ConcurrencyOptions
        {
            PreventDuplicateExecution = false
        });

        const string deviceKey = "NO_LOCK_DEV";
        var handle1 = await guard.TryAcquireAsync(deviceKey);
        var handle2 = await guard.TryAcquireAsync(deviceKey);

        handle1.ShouldNotBeNull();
        handle2.ShouldNotBeNull();

        await handle1.DisposeAsync();
        await handle2.DisposeAsync();
    }

    [Fact]
    public async Task DisposeAsync_WhileLockHeld_ReleaserDoesNotThrow()
    {
        var guard = new SingleFlightConcurrencyGuard(new ConcurrencyOptions
        {
            Mode = BusyHandlingMode.EnqueueFifo
        });

        var lease = await guard.AcquireAsync("dynamic-key-1");
        await guard.DisposeAsync();

        // Releasing after guard disposal must cleanly dispose the deferred semaphore without throwing.
        await Should.NotThrowAsync(async () => await lease.DisposeAsync());
    }
}
