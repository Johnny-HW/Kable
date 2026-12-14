namespace Kable.Security.Tests.Guards;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Common.Testing.IO;
using Common.Testing.Traits;
using Kable.Core.Security;
using Kable.Security.Guards;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class LaunchGuardTests : IDisposable
{
    private readonly TempDirectoryScope _tempScope = new("Kable_LaunchGuardTests");

    public void Dispose() => _tempScope.Dispose();

    [Theory]
    [InlineData("run.bat")]
    [InlineData("script.cmd")]
    [InlineData("hack.ps1")]
    [InlineData("evil.vbs")]
    [InlineData("deploy.sh")]
    public async Task Validate_DisallowedExtensions_ThrowsSecurityValidationException(string fileName)
    {
        var guard = new PathAndHashLaunchGuard(new LaunchGuardOptions
        {
            EnableAllowlistOnly = false
        });

        var filePath = _tempScope.GetPath(fileName);
        var ex = await Should.ThrowAsync<SecurityValidationException>(async () =>
        {
            await guard.ValidateAndNormalizeAsync(filePath);
        });

        ex.Message.ShouldContain("strictly prohibited");
    }

    [Theory]
    [InlineData("arg1 & evil.exe")]
    [InlineData("arg1 | evil.exe")]
    [InlineData("arg1; rm -rf /")]
    [InlineData("`whoami`")]
    [InlineData("$env:PATH")]
    [InlineData("output > secret.txt")]
    public async Task Validate_ShellInjectionArguments_ThrowsSecurityValidationException(string maliciousArgs)
    {
        var guard = new PathAndHashLaunchGuard();
        var safeExe = _tempScope.GetPath("app.exe");

        var ex = await Should.ThrowAsync<SecurityValidationException>(async () =>
        {
            await guard.ValidateAndNormalizeAsync(safeExe, maliciousArgs);
        });

        ex.Message.ShouldContain("shell injection");
    }

    [Fact]
    public async Task Validate_PathTraversal_ThrowsWhenOutsideAllowedDirectory()
    {
        var subDir = _tempScope.CreateDirectory("safe_bin");

        var guard = new PathAndHashLaunchGuard(new LaunchGuardOptions
        {
            EnableAllowlistOnly = true,
            AllowedDirectories = { subDir }
        });

        // 상대 경로 트래버설을 통해 상위 폴더의 파일을 지정
        var traversalPath = Path.Combine(subDir, "..", "outside.exe");

        var ex = await Should.ThrowAsync<SecurityValidationException>(async () =>
        {
            await guard.ValidateAndNormalizeAsync(traversalPath);
        });

        ex.Message.ShouldContain("not within any allowed execution directory");
    }

    [Fact]
    public async Task Validate_AllowedExecutableNames_RejectsUnlistedExecutable()
    {
        var guard = new PathAndHashLaunchGuard(new LaunchGuardOptions
        {
            EnableAllowlistOnly = true,
            AllowedDirectories = { _tempScope.DirectoryPath },
            AllowedExecutableNames = { "Kable.Worker.exe", "ffmpeg.exe" }
        });

        var unlistedExe = _tempScope.GetPath("unknown_tool.exe");
        var ex = await Should.ThrowAsync<SecurityValidationException>(async () =>
        {
            await guard.ValidateAndNormalizeAsync(unlistedExe);
        });

        ex.Message.ShouldContain("not in the allowed executables list");
    }

    [Fact]
    public async Task Validate_AllowedExecutable_SucceedsAndNormalizesPath()
    {
        var guard = new PathAndHashLaunchGuard(new LaunchGuardOptions
        {
            EnableAllowlistOnly = true,
            AllowedDirectories = { _tempScope.DirectoryPath },
            AllowedExecutableNames = { "Kable.Worker.exe" }
        });

        var targetExe = _tempScope.GetPath("Kable.Worker.exe");
        var normalized = await guard.ValidateAndNormalizeAsync(targetExe, "--port 9000");

        normalized.ShouldBe(Path.GetFullPath(targetExe));
    }

    [Fact]
    public async Task Validate_Sha256Hash_PassesWhenHashMatches_FailsWhenTampered()
    {
        var exePath = _tempScope.GetPath("secure_tool.exe");
        var originalBytes = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        await File.WriteAllBytesAsync(exePath, originalBytes);

        var expectedHash = Convert.ToHexString(SHA256.HashData(originalBytes)).ToLowerInvariant();

        var guard = new PathAndHashLaunchGuard(new LaunchGuardOptions
        {
            EnableAllowlistOnly = true,
            AllowedDirectories = { _tempScope.DirectoryPath },
            AllowedSha256Hashes = { ["secure_tool.exe"] = expectedHash }
        });

        // 1. 원본 해시와 일치하므로 통과
        var validatedPath = await guard.ValidateAndNormalizeAsync(exePath);
        validatedPath.ShouldBe(Path.GetFullPath(exePath));

        // 2. 파일 변조(Tampering) 발생
        var tamperedBytes = new byte[] { 9, 9, 9, 9, 9, 9, 9, 9 };
        await File.WriteAllBytesAsync(exePath, tamperedBytes);

        var ex = await Should.ThrowAsync<SecurityValidationException>(async () =>
        {
            await guard.ValidateAndNormalizeAsync(exePath);
        });

        ex.Message.ShouldContain("Binary hash mismatch");
    }

    [Fact]
    public async Task Validate_DefaultAllowlistOnlyWithNoRules_FailsClosed()
    {
        var guard = new PathAndHashLaunchGuard();
        var exePath = _tempScope.GetPath("any_tool.exe");

        var ex = await Should.ThrowAsync<SecurityValidationException>(async () =>
        {
            await guard.ValidateAndNormalizeAsync(exePath);
        });

        ex.Message.ShouldContain("no allowed directories");
    }

    [Fact]
    public async Task Validate_AllowedSha256Hashes_RejectsUnpinnedExecutableAndPrefersFullPath()
    {
        var pinnedPath = _tempScope.GetPath("pinned.exe");
        var unpinnedPath = _tempScope.GetPath("unpinned.exe");
        var bytes = new byte[] { 10, 20, 30, 40 };
        await File.WriteAllBytesAsync(pinnedPath, bytes);
        await File.WriteAllBytesAsync(unpinnedPath, bytes);

        var expectedHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var fullPinnedPath = Path.GetFullPath(pinnedPath);

        var guard = new PathAndHashLaunchGuard(new LaunchGuardOptions
        {
            EnableAllowlistOnly = true,
            AllowedDirectories = { _tempScope.DirectoryPath },
            AllowedSha256Hashes =
            {
                ["pinned.exe"] = new string('0', 64),
                [fullPinnedPath] = expectedHash
            }
        });

        // Full path entry takes precedence over filename entry
        var validated = await guard.ValidateAndNormalizeAsync(pinnedPath);
        validated.ShouldBe(fullPinnedPath);

        // Unpinned binary in allowed directory must be rejected when AllowedSha256Hashes is configured
        var ex = await Should.ThrowAsync<SecurityValidationException>(async () =>
        {
            await guard.ValidateAndNormalizeAsync(unpinnedPath);
        });
        ex.Message.ShouldContain("approved SHA-256 hash");
    }
}
