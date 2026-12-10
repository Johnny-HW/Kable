namespace Kable.Gem.Tests.Spooling;

using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Spooling;
using Microsoft.Data.Sqlite;
using Xunit;

public sealed class SqliteGemSpoolWalAndPathTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public SqliteGemSpoolWalAndPathTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "kable-gem-wal-tests", Guid.NewGuid().ToString("N"));
        _dbPath = Path.Combine(_tempDir, "spool.db");
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }

        return Task.CompletedTask;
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
            Assert.True(await store.EnqueueAsync(6, 11, payload));
        }

        string walPath = _dbPath + "-wal";
        Assert.True(File.Exists(walPath));
        Assert.True(new FileInfo(walPath).Length > 0);

        if (usePurge)
        {
            await store.PurgeAsync();
        }
        else
        {
            var batch = await store.PeekBatchAsync(100);
            Assert.Equal(16, batch.Count);
            await store.DeleteUpToAsync(batch[^1].SequenceId);
        }

        Assert.Equal(0, (await store.GetStatsAsync()).Count);
        Assert.Equal(0L, new FileInfo(walPath).Length);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(4096L)]
    [InlineData(GemOptions.DefaultSpoolJournalSizeLimitBytes)]
    public async Task JournalSizeLimit_AppliesConfiguredPragma(long expectedLimit)
    {
        await using var conn = new SqliteConnection(SqliteSpoolSql.BuildConnectionString(_dbPath));
        Directory.CreateDirectory(_tempDir);
        await conn.OpenAsync();

        await using (var store = new SqliteGemSpoolStore(
            () => conn,
            ownsConnection: false,
            journalSizeLimitBytes: expectedLimit))
        {
            Assert.True(await store.EnqueueAsync(6, 11, new byte[] { 1 }));
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_size_limit;";
        object? result = await cmd.ExecuteScalarAsync();
        Assert.Equal(expectedLimit, Convert.ToInt64(result, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void NegativeJournalSizeLimit_ThrowsArgumentOutOfRangeException()
    {
        var options = new GemOptions
        {
            SpoolDatabasePath = _dbPath,
            SpoolJournalSizeLimitBytes = -1
        };

        Assert.Throws<ArgumentOutOfRangeException>(() => options.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqliteGemSpoolStore(options));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqliteGemSpoolStore(_dbPath, journalSizeLimitBytes: -5));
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

        ArgumentException ex = Assert.ThrowsAny<ArgumentException>(() => GemSpoolPathValidator.ValidateLocalPath(path));
        if (!string.IsNullOrWhiteSpace(path))
        {
            Assert.Contains("local filesystem path", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.ThrowsAny<ArgumentException>(() => new SqliteGemSpoolStore(path));

            var options = new GemOptions { SpoolDatabasePath = path };
            Assert.ThrowsAny<ArgumentException>(() => options.Validate());
        }
    }

    [Theory]
    [InlineData(DriveType.Fixed, true)]
    [InlineData(DriveType.Removable, true)]
    [InlineData(DriveType.Network, false)]
    public void PathValidator_RejectsMappedNetworkDrives(DriveType driveType, bool expectedValid)
    {
        string samplePath = Path.Combine(_tempDir, "mapped.db");
        if (expectedValid)
        {
            GemSpoolPathValidator.ValidateLocalPath(samplePath, _ => driveType);
        }
        else
        {
            ArgumentException ex = Assert.Throws<ArgumentException>(
                () => GemSpoolPathValidator.ValidateLocalPath(samplePath, _ => driveType));
            Assert.Contains("local filesystem path", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }
}
