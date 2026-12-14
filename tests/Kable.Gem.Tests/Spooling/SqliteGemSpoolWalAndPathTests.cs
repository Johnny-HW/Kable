namespace Kable.Gem.Tests.Spooling;

using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Common.Testing.IO;
using Kable.Gem.Abstractions;
using Kable.Gem.Spooling;
using Microsoft.Data.Sqlite;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class SqliteGemSpoolWalAndPathTests : IAsyncLifetime
{
    private readonly TempDirectoryScope _tempScope = new("kable-gem-wal-tests");
    private readonly string _dbPath;

    public SqliteGemSpoolWalAndPathTests()
    {
        _dbPath = _tempScope.GetPath("spool.db");
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync()
    {
        _tempScope.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WalFile_TruncatesToZeroBytes_AfterPurgeOrCompleteTransmit(bool usePurge)
    {
        const long journalLimit = 65_536;
        await using var store = new SqliteGemSpoolStore(
            _dbPath,
            maxSpoolCount: 100,
            GemSpoolFullPolicy.Overwrite,
            journalSizeLimitBytes: journalLimit);

        byte[] payload = new byte[1024];
        for (int i = 0; i < 16; i++)
        {
            payload[0] = (byte)i;
            (await store.EnqueueAsync(6, 11, payload)).ShouldBeTrue();
        }

        string walPath = _dbPath + "-wal";
        File.Exists(walPath).ShouldBeTrue();
        (new FileInfo(walPath).Length > 0).ShouldBeTrue();

        if (usePurge)
        {
            await store.PurgeAsync();
        }
        else
        {
            var batch = await store.PeekBatchAsync(100);
            batch.Count.ShouldBe(16);
            await store.DeleteUpToAsync(batch[^1].SequenceId);
        }

        ((await store.GetStatsAsync()).Count).ShouldBe(0);
        (new FileInfo(walPath).Length).ShouldBe(0L);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(4096L)]
    [InlineData(GemOptions.DefaultSpoolJournalSizeLimitBytes)]
    public async Task JournalSizeLimit_AppliesConfiguredPragma(long expectedLimit)
    {
        await using var conn = new SqliteConnection(SqliteSpoolSql.BuildConnectionString(_dbPath));
        Directory.CreateDirectory(_tempScope.DirectoryPath);
        await conn.OpenAsync();

        await using (var store = new SqliteGemSpoolStore(
            () => conn,
            ownsConnection: false,
            journalSizeLimitBytes: expectedLimit))
        {
            (await store.EnqueueAsync(6, 11, new byte[] { 1 })).ShouldBeTrue();
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_size_limit;";
        object? result = await cmd.ExecuteScalarAsync();
        (Convert.ToInt64(result, CultureInfo.InvariantCulture)).ShouldBe(expectedLimit);
    }

    [Fact]
    public void NegativeJournalSizeLimit_ThrowsArgumentOutOfRangeException()
    {
        var options = new GemOptions
        {
            SpoolDatabasePath = _dbPath,
            SpoolJournalSizeLimitBytes = -1
        };

        Should.Throw<ArgumentOutOfRangeException>(() => options.Validate());
        Should.Throw<ArgumentOutOfRangeException>(() => new SqliteGemSpoolStore(options));
        Should.Throw<ArgumentOutOfRangeException>(() => new SqliteGemSpoolStore(_dbPath, journalSizeLimitBytes: -5));
    }

    [Theory]
    [InlineData(":memory:", true)]
    [InlineData("file::memory:?cache=shared", true)]
    [InlineData("local-spool.db", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("bad\0spool.db", false)]
    [InlineData(@"\\fileserver\share\spool.db", false)]
    [InlineData("//fileserver/share/spool.db", false)]
    [InlineData(@"\\?\UNC\fileserver\share\spool.db", false)]
    [InlineData("file://remote/share/spool.db", false)]
    public void PathValidator_EnforcesLocalFilesystemPaths(string path, bool expectedValid)
    {
        if (expectedValid)
        {
            GemSpoolPathValidator.ValidateLocalPath(path);
            return;
        }

        ArgumentException ex = Should.Throw<ArgumentException>(() => GemSpoolPathValidator.ValidateLocalPath(path));
        if (!string.IsNullOrWhiteSpace(path))
        {
            ex.Message.ShouldContain("local filesystem path", Case.Insensitive);
            Should.Throw<ArgumentException>(() => new SqliteGemSpoolStore(path));

            var options = new GemOptions { SpoolDatabasePath = path };
            Should.Throw<ArgumentException>(() => options.Validate());
        }
    }

    [Theory]
    [InlineData(DriveType.Fixed, true)]
    [InlineData(DriveType.Removable, true)]
    [InlineData(DriveType.Network, false)]
    public void PathValidator_RejectsMappedNetworkDrives(DriveType driveType, bool expectedValid)
    {
        string samplePath = _tempScope.GetPath("mapped.db");
        if (expectedValid)
        {
            GemSpoolPathValidator.ValidateLocalPath(samplePath, _ => driveType);
        }
        else
        {
            ArgumentException ex = Should.Throw<ArgumentException>(
                () => GemSpoolPathValidator.ValidateLocalPath(samplePath, _ => driveType));
            ex.Message.ShouldContain("local filesystem path", Case.Insensitive);
        }
    }
}
