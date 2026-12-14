namespace Kable.Host.Tests;

using System;
using System.IO;
using System.Threading.Tasks;
using Common.Testing.IO;
using Common.Testing.Traits;
using Kable.Core.Security;
using Kable.Host.Execution;
using Kable.Security.Guards;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GuardedProcessLauncherTests : IDisposable
{
    private readonly TempDirectoryScope _tempScope = new("kable-launcher");

    public void Dispose() => _tempScope.Dispose();

    [Fact]
    public async Task LaunchAsync_MaliciousScriptExtension_ThrowsSecurityValidationException()
    {
        var launchGuard = new PathAndHashLaunchGuard(new LaunchGuardOptions
        {
            EnableAllowlistOnly = false
        });
        var concurrencyGuard = new SingleFlightConcurrencyGuard();
        var launcher = new GuardedProcessLauncher(launchGuard, concurrencyGuard);

        var badCommand = new LaunchCommand
        {
            ExecutablePath = _tempScope.GetPath("malicious.bat")
        };

        await Should.ThrowAsync<SecurityValidationException>(async () => await launcher.LaunchAsync(badCommand));
    }

    [Fact]
    public async Task LaunchAsync_ShellInjectionArguments_ThrowsSecurityValidationException()
    {
        var launchGuard = new PathAndHashLaunchGuard();
        var concurrencyGuard = new SingleFlightConcurrencyGuard();
        var launcher = new GuardedProcessLauncher(launchGuard, concurrencyGuard);

        var badCommand = new LaunchCommand
        {
            ExecutablePath = _tempScope.GetPath("safe.exe"),
            Arguments = "run & echo hacked"
        };

        var ex = await Should.ThrowAsync<SecurityValidationException>(async () => await launcher.LaunchAsync(badCommand));
        ex.Message.ShouldContain("shell injection");
    }

    [Fact]
    public async Task LaunchAsync_WhenAlreadyRunning_ThrowsDeviceBusyException()
    {
        var launchGuard = new PathAndHashLaunchGuard(new LaunchGuardOptions
        {
            EnableAllowlistOnly = false
        });
        var concurrencyGuard = new SingleFlightConcurrencyGuard(new ConcurrencyOptions
        {
            Mode = BusyHandlingMode.RejectImmediately
        });
        var launcher = new GuardedProcessLauncher(launchGuard, concurrencyGuard);

        var targetFile = _tempScope.GetPath("dummy_worker.exe");
        var normalized = Path.GetFullPath(targetFile);

        // 이미 락이 잡혀 있는 상황 시뮬레이션
        var handle = await concurrencyGuard.AcquireAsync(normalized);

        var cmd = new LaunchCommand
        {
            ExecutablePath = targetFile
        };

        var ex = await Should.ThrowAsync<DeviceBusyException>(async () => await launcher.LaunchAsync(cmd));
        ex.ResourceKey.ShouldBe(normalized);

        await handle.DisposeAsync();
    }

    [Theory]
    [InlineData("PATH")]
    [InlineData("DOTNET_STARTUP_HOOKS")]
    [InlineData("LD_PRELOAD")]
    [InlineData("CORECLR_PROFILER")]
    public async Task LaunchAsync_ProhibitedEnvironmentVariable_ThrowsSecurityValidationException(string envKey)
    {
        var launchGuard = new PathAndHashLaunchGuard(new LaunchGuardOptions { EnableAllowlistOnly = false });
        var concurrencyGuard = new SingleFlightConcurrencyGuard();
        var launcher = new GuardedProcessLauncher(launchGuard, concurrencyGuard);

        var cmd = new LaunchCommand
        {
            ExecutablePath = _tempScope.GetPath("safe.exe"),
            EnvironmentVariables = new System.Collections.Generic.Dictionary<string, string> { [envKey] = "evil" }
        };

        var ex = await Should.ThrowAsync<SecurityValidationException>(async () => await launcher.LaunchAsync(cmd));
        ex.Message.ShouldContain("prohibited environment variable");
    }

    [Fact]
    public async Task LaunchAsync_NonExistentWorkingDirectory_ThrowsSecurityValidationException()
    {
        var launchGuard = new PathAndHashLaunchGuard(new LaunchGuardOptions { EnableAllowlistOnly = false });
        var concurrencyGuard = new SingleFlightConcurrencyGuard();
        var launcher = new GuardedProcessLauncher(launchGuard, concurrencyGuard);

        var cmd = new LaunchCommand
        {
            ExecutablePath = _tempScope.GetPath("safe.exe"),
            WorkingDirectory = _tempScope.GetPath("does_not_exist")
        };

        var ex = await Should.ThrowAsync<SecurityValidationException>(async () => await launcher.LaunchAsync(cmd));
        ex.Message.ShouldContain("does not exist");
    }
}
