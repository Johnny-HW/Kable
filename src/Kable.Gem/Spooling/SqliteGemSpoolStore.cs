namespace Kable.Gem.Spooling;

using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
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
    private readonly bool _ownsConnection;
    private readonly string? _databasePath;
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
        : this(
            new SqliteConnection(SqliteSpoolSql.BuildConnectionString(
                !string.IsNullOrWhiteSpace(databasePath)
                    ? databasePath
                    : throw new ArgumentException("Database path cannot be null or whitespace.", nameof(databasePath)))),
            ownsConnection: true,
            databasePath,
            maxSpoolCount,
            fullPolicy,
            timeProvider)
    {
    }

    public SqliteGemSpoolStore(
        Func<SqliteConnection> connectionFactory,
        bool ownsConnection = true,
        int maxSpoolCount = 10_000,
        GemSpoolFullPolicy fullPolicy = GemSpoolFullPolicy.Overwrite,
        TimeProvider? timeProvider = null)
        : this(
            (connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory)))()
                ?? throw new InvalidOperationException("SqliteConnection factory returned null."),
            ownsConnection,
            databasePath: null,
            maxSpoolCount,
            fullPolicy,
            timeProvider)
    {
    }

    private SqliteGemSpoolStore(
        SqliteConnection connection,
        bool ownsConnection,
        string? databasePath,
        int maxSpoolCount,
        GemSpoolFullPolicy fullPolicy,
        TimeProvider? timeProvider)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSpoolCount, 1);
        if (!Enum.IsDefined(fullPolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(fullPolicy), fullPolicy, "Unsupported spool full policy.");
        }

        _connection = connection;
        _ownsConnection = ownsConnection;
        _databasePath = databasePath;
        _maxSpoolCount = maxSpoolCount;
        _fullPolicy = fullPolicy;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<bool> EnqueueAsync(
        byte stream,
        byte function,
        ReadOnlyMemory<byte> body,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        byte[] payload = body.IsEmpty ? Array.Empty<byte>() : body.ToArray();
        return RunGatedAsync(async token =>
        {
            DbTransaction tx = await _connection.BeginTransactionAsync(token).ConfigureAwait(false);
            await using (tx.ConfigureAwait(false))
            {
                long count = await SqliteSpoolSql.CountMessagesAsync(_connection, tx, token).ConfigureAwait(false);
                if (count >= _maxSpoolCount)
                {
                    if (_fullPolicy == GemSpoolFullPolicy.DiscardNew)
                    {
                        await SqliteSpoolSql.ExecuteNonQueryAsync(
                            _connection,
                            tx,
                            "UPDATE SpoolMetadata SET TotalDropped = TotalDropped + 1 WHERE Id = 1;",
                            token).ConfigureAwait(false);
                        await tx.CommitAsync(token).ConfigureAwait(false);
                        return false;
                    }

                    int evicted = await SqliteSpoolSql.DeleteOldestAsync(
                        _connection,
                        tx,
                        count - _maxSpoolCount + 1,
                        token).ConfigureAwait(false);
                    if (evicted > 0)
                    {
                        await SqliteSpoolSql.IncrementCounterAsync(
                            _connection,
                            tx,
                            "UPDATE SpoolMetadata SET TotalDropped = TotalDropped + @delta WHERE Id = 1;",
                            evicted,
                            token).ConfigureAwait(false);
                    }
                }

                long ticks = _timeProvider.GetUtcNow().UtcTicks;
                await SqliteSpoolSql.InsertMessageAsync(_connection, tx, stream, function, replyExpected, payload, ticks, token)
                    .ConfigureAwait(false);
                await SqliteSpoolSql.ExecuteNonQueryAsync(
                    _connection,
                    tx,
                    "UPDATE SpoolMetadata SET TotalEnqueued = TotalEnqueued + 1 WHERE Id = 1;",
                    token).ConfigureAwait(false);

                await tx.CommitAsync(token).ConfigureAwait(false);
                return true;
            }
        }, ct);
    }

    public Task<IReadOnlyList<GemSpoolRecord>> PeekBatchAsync(int maxCount, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(maxCount);
        if (maxCount == 0)
        {
            return Task.FromResult<IReadOnlyList<GemSpoolRecord>>(Array.Empty<GemSpoolRecord>());
        }

        return RunGatedAsync(
            token => SqliteSpoolSql.PeekBatchAsync(_connection, maxCount, token),
            ct);
    }

    public Task DeleteUpToAsync(long maxSequenceId, CancellationToken ct = default)
        => RunGatedAsync(async token =>
        {
            DbTransaction tx = await _connection.BeginTransactionAsync(token).ConfigureAwait(false);
            await using (tx.ConfigureAwait(false))
            {
                int deleted = await SqliteSpoolSql.DeleteUpToAsync(_connection, tx, maxSequenceId, token).ConfigureAwait(false);
                if (deleted > 0)
                {
                    await SqliteSpoolSql.IncrementCounterAsync(
                        _connection,
                        tx,
                        "UPDATE SpoolMetadata SET TotalTransmitted = TotalTransmitted + @delta WHERE Id = 1;",
                        deleted,
                        token).ConfigureAwait(false);
                }

                await tx.CommitAsync(token).ConfigureAwait(false);
            }

            return true;
        }, ct);

    public Task PurgeAsync(CancellationToken ct = default)
        => RunGatedAsync(async token =>
        {
            await SqliteSpoolSql.ExecuteNonQueryAsync(_connection, tx: null, "DELETE FROM SpoolMessages;", token)
                .ConfigureAwait(false);
            return true;
        }, ct);

    public Task<GemSpoolStats> GetStatsAsync(CancellationToken ct = default)
        => RunGatedAsync(token => SqliteSpoolSql.ReadStatsAsync(_connection, token), ct);

    [SuppressMessage(
        "IDisposableAnalyzers.Correctness",
        "IDISP007:Don't dispose injected",
        Justification = "Disposes connection only when owned by this store.")]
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
            if (_ownsConnection)
            {
                await _connection.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private async Task<T> RunGatedAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await EnsureInitializedAsync(ct).ConfigureAwait(false);
            return await action(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureInitializedAsync(CancellationToken ct)
    {
        if (_initialized)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_databasePath) &&
            !string.Equals(_databasePath, ":memory:", StringComparison.OrdinalIgnoreCase) &&
            !_databasePath.StartsWith("file::memory:", StringComparison.OrdinalIgnoreCase))
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(_databasePath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        if (_connection.State != ConnectionState.Open)
        {
            await _connection.OpenAsync(ct).ConfigureAwait(false);
        }

        await SqliteSpoolSql.InitializeSchemaAsync(_connection, ct).ConfigureAwait(false);
        _initialized = true;
    }
}
