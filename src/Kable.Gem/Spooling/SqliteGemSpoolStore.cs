namespace Kable.Gem.Spooling;

using System;
using System.Collections.Generic;
using System.Data;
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
    public const long DefaultJournalSizeLimitBytes = GemOptions.DefaultSpoolJournalSizeLimitBytes;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SqliteConnection _connection;
    private readonly bool _ownsConnection;
    private readonly string? _databasePath;
    private readonly int _maxSpoolCount;
    private readonly GemSpoolFullPolicy _fullPolicy;
    private readonly TimeProvider _timeProvider;
    private readonly long _journalSizeLimitBytes;
    private bool _initialized;
    private bool _disposed;

    public SqliteGemSpoolStore(GemOptions options)
        : this(
            ValidateOptionsAndGetPath(options),
            options!.MaxSpoolCount,
            options.SpoolFullPolicy,
            options.TimeProvider,
            options.SpoolJournalSizeLimitBytes)
    {
    }

    public SqliteGemSpoolStore(
        string databasePath,
        int maxSpoolCount = 10_000,
        GemSpoolFullPolicy fullPolicy = GemSpoolFullPolicy.Overwrite,
        TimeProvider? timeProvider = null,
        long journalSizeLimitBytes = DefaultJournalSizeLimitBytes)
        : this(
            CreateValidatedConnection(databasePath),
            ownsConnection: true,
            databasePath,
            maxSpoolCount,
            fullPolicy,
            timeProvider,
            journalSizeLimitBytes)
    {
    }

    public SqliteGemSpoolStore(
        Func<SqliteConnection> connectionFactory,
        bool ownsConnection = true,
        int maxSpoolCount = 10_000,
        GemSpoolFullPolicy fullPolicy = GemSpoolFullPolicy.Overwrite,
        TimeProvider? timeProvider = null,
        long journalSizeLimitBytes = DefaultJournalSizeLimitBytes)
        : this(
            (connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory)))()
                ?? throw new InvalidOperationException("SqliteConnection factory returned null."),
            ownsConnection,
            databasePath: null,
            maxSpoolCount,
            fullPolicy,
            timeProvider,
            journalSizeLimitBytes)
    {
    }

    private SqliteGemSpoolStore(
        SqliteConnection connection,
        bool ownsConnection,
        string? databasePath,
        int maxSpoolCount,
        GemSpoolFullPolicy fullPolicy,
        TimeProvider? timeProvider,
        long journalSizeLimitBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSpoolCount, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(journalSizeLimitBytes);
        if (!Enum.IsDefined(fullPolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(fullPolicy), fullPolicy, "Unsupported spool full policy.");
        }

        if (databasePath is null && !string.IsNullOrWhiteSpace(connection.DataSource))
        {
            GemSpoolPathValidator.ValidateLocalPath(connection.DataSource);
        }

        _connection = connection;
        _ownsConnection = ownsConnection;
        _databasePath = databasePath;
        _maxSpoolCount = maxSpoolCount;
        _fullPolicy = fullPolicy;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _journalSizeLimitBytes = journalSizeLimitBytes;
    }

    public Task<bool> EnqueueAsync(
        byte stream,
        byte function,
        ReadOnlyMemory<byte> body,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        byte[] payload = body.IsEmpty ? Array.Empty<byte>() : body.ToArray();
        return RunGatedAsync(
            token => SqliteSpoolTransactions.EnqueueWithPolicyAsync(
                _connection,
                stream,
                function,
                replyExpected,
                payload,
                _maxSpoolCount,
                _fullPolicy,
                _timeProvider.GetUtcNow().UtcTicks,
                token),
            ct);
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
        => RunGatedAsync(
            async token =>
            {
                await SqliteSpoolTransactions.DeleteUpToAndCheckpointAsync(_connection, maxSequenceId, token)
                    .ConfigureAwait(false);
                return true;
            },
            ct);

    public Task PurgeAsync(CancellationToken ct = default)
        => RunGatedAsync(
            async token =>
            {
                await SqliteSpoolTransactions.PurgeAndCheckpointAsync(_connection, token).ConfigureAwait(false);
                return true;
            },
            ct);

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
            !GemSpoolPathValidator.IsInMemoryPath(_databasePath))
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

        await SqliteSpoolSql.InitializeSchemaAsync(_connection, _journalSizeLimitBytes, ct).ConfigureAwait(false);
        _initialized = true;
    }

    private static string ValidateOptionsAndGetPath(GemOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        return options.SpoolDatabasePath
               ?? throw new ArgumentException("SpoolDatabasePath must be configured.", nameof(options));
    }

    private static SqliteConnection CreateValidatedConnection(string databasePath)
    {
        GemSpoolPathValidator.ValidateLocalPath(databasePath);
        return new SqliteConnection(SqliteSpoolSql.BuildConnectionString(databasePath));
    }
}
