namespace Kable.Gem.Spooling;

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Microsoft.Data.Sqlite;

/// <summary>
/// Persistent SQLite WAL-backed <see cref="IGemSpoolStore"/> implementation.
/// </summary>
public sealed class SqliteGemSpoolStore : IGemSpoolStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SqliteConnection _connection;
    private readonly string _databasePath;
    private readonly int _maxSpoolCount;
    private readonly GemSpoolFullPolicy _fullPolicy;
    private readonly TimeProvider _timeProvider;
    private bool _initialized;
    private bool _disposed;

    public SqliteGemSpoolStore(GemOptions options)
        : this(
            (options ?? throw new ArgumentNullException(nameof(options))).SpoolDatabasePath
                ?? throw new ArgumentException("SpoolDatabasePath must be configured.", nameof(options)),
            options.MaxSpoolCount,
            options.SpoolFullPolicy,
            options.TimeProvider)
    {
    }

    public SqliteGemSpoolStore(
        string databasePath,
        int maxSpoolCount = 10_000,
        GemSpoolFullPolicy fullPolicy = GemSpoolFullPolicy.Overwrite,
        TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSpoolCount, 1);
        if (!Enum.IsDefined(fullPolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(fullPolicy), fullPolicy, "Unsupported spool full policy.");
        }

        _databasePath = databasePath;
        _maxSpoolCount = maxSpoolCount;
        _fullPolicy = fullPolicy;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _connection = new SqliteConnection(BuildConnectionString(databasePath));
    }

    public async Task<bool> EnqueueAsync(
        byte stream,
        byte function,
        ReadOnlyMemory<byte> body,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        byte[] payload = body.IsEmpty ? Array.Empty<byte>() : body.ToArray();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await EnsureInitializedAsync(ct).ConfigureAwait(false);
            DbTransaction tx = await _connection!.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (tx.ConfigureAwait(false))
            {
                long count = await SqliteSpoolSql.CountMessagesAsync(_connection, tx, ct).ConfigureAwait(false);
                if (count >= _maxSpoolCount)
                {
                    if (_fullPolicy == GemSpoolFullPolicy.DiscardNew)
                    {
                        await SqliteSpoolSql.ExecuteNonQueryAsync(
                            _connection,
                            tx,
                            "UPDATE SpoolMetadata SET TotalDropped = TotalDropped + 1 WHERE Id = 1;",
                            ct).ConfigureAwait(false);
                        await tx.CommitAsync(ct).ConfigureAwait(false);
                        return false;
                    }

                    int evicted = await SqliteSpoolSql.DeleteOldestAsync(
                        _connection,
                        tx,
                        count - _maxSpoolCount + 1,
                        ct).ConfigureAwait(false);
                    if (evicted > 0)
                    {
                        await SqliteSpoolSql.IncrementCounterAsync(
                            _connection,
                            tx,
                            "UPDATE SpoolMetadata SET TotalDropped = TotalDropped + @delta WHERE Id = 1;",
                            evicted,
                            ct).ConfigureAwait(false);
                    }
                }

                long ticks = _timeProvider.GetUtcNow().UtcTicks;
                await SqliteSpoolSql.InsertMessageAsync(_connection, tx, stream, function, replyExpected, payload, ticks, ct)
                    .ConfigureAwait(false);
                await SqliteSpoolSql.ExecuteNonQueryAsync(
                    _connection,
                    tx,
                    "UPDATE SpoolMetadata SET TotalEnqueued = TotalEnqueued + 1 WHERE Id = 1;",
                    ct).ConfigureAwait(false);

                await tx.CommitAsync(ct).ConfigureAwait(false);
                return true;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<GemSpoolRecord>> PeekBatchAsync(int maxCount, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(maxCount);
        if (maxCount == 0)
        {
            return Array.Empty<GemSpoolRecord>();
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await EnsureInitializedAsync(ct).ConfigureAwait(false);
            return await SqliteSpoolSql.PeekBatchAsync(_connection!, maxCount, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteUpToAsync(long maxSequenceId, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await EnsureInitializedAsync(ct).ConfigureAwait(false);
            DbTransaction tx = await _connection!.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (tx.ConfigureAwait(false))
            {
                int deleted = await SqliteSpoolSql.DeleteUpToAsync(_connection, tx, maxSequenceId, ct).ConfigureAwait(false);
                if (deleted > 0)
                {
                    await SqliteSpoolSql.IncrementCounterAsync(
                        _connection,
                        tx,
                        "UPDATE SpoolMetadata SET TotalTransmitted = TotalTransmitted + @delta WHERE Id = 1;",
                        deleted,
                        ct).ConfigureAwait(false);
                }

                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task PurgeAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await EnsureInitializedAsync(ct).ConfigureAwait(false);
            await SqliteSpoolSql.ExecuteNonQueryAsync(_connection!, tx: null, "DELETE FROM SpoolMessages;", ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GemSpoolStats> GetStatsAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await EnsureInitializedAsync(ct).ConfigureAwait(false);
            return await SqliteSpoolSql.ReadStatsAsync(_connection!, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private async Task EnsureInitializedAsync(CancellationToken ct)
    {
        if (_initialized)
        {
            return;
        }

        if (!string.Equals(_databasePath, ":memory:", StringComparison.OrdinalIgnoreCase) &&
            !_databasePath.StartsWith("file::memory:", StringComparison.OrdinalIgnoreCase))
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(_databasePath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        await _connection.OpenAsync(ct).ConfigureAwait(false);
        await SqliteSpoolSql.InitializeSchemaAsync(_connection, ct).ConfigureAwait(false);
        _initialized = true;
    }

    private static string BuildConnectionString(string databasePath)
        => new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ConnectionString;
}
