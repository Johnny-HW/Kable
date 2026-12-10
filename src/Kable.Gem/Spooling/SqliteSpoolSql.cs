namespace Kable.Gem.Spooling;

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Microsoft.Data.Sqlite;

internal static class SqliteSpoolSql
{
    private const string InitSql = """
        PRAGMA journal_mode=WAL;
        PRAGMA synchronous=FULL;
        PRAGMA busy_timeout=5000;
        CREATE TABLE IF NOT EXISTS SpoolMessages (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            Stream INTEGER NOT NULL,
            Function INTEGER NOT NULL,
            ReplyExpected INTEGER NOT NULL,
            Body BLOB NOT NULL,
            EnqueuedUtcTicks INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS SpoolMetadata (
            Id INTEGER PRIMARY KEY CHECK (Id = 1),
            TotalEnqueued INTEGER NOT NULL,
            TotalTransmitted INTEGER NOT NULL,
            TotalDropped INTEGER NOT NULL
        );
        INSERT OR IGNORE INTO SpoolMetadata (Id, TotalEnqueued, TotalTransmitted, TotalDropped)
        VALUES (1, 0, 0, 0);
        """;

    public static async Task InitializeSchemaAsync(
        SqliteConnection conn,
        long journalSizeLimitBytes,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(journalSizeLimitBytes);
        string sql = string.Create(
            CultureInfo.InvariantCulture,
            $"{InitSql}\nPRAGMA journal_size_limit={journalSizeLimitBytes};");
        await ExecuteNonQueryAsync(conn, tx: null, sql, ct).ConfigureAwait(false);
    }

    public static Task CheckpointTruncateAsync(SqliteConnection conn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(conn);
        if (IsInMemoryConnection(conn))
        {
            return Task.CompletedTask;
        }

        return ExecuteNonQueryAsync(conn, tx: null, "PRAGMA wal_checkpoint(TRUNCATE);", ct);
    }

    private static bool IsInMemoryConnection(SqliteConnection conn)
    {
        string dataSource = conn.DataSource;
        if (string.IsNullOrWhiteSpace(dataSource))
        {
            var builder = new SqliteConnectionStringBuilder(conn.ConnectionString);
            if (builder.Mode == SqliteOpenMode.Memory)
            {
                return true;
            }

            dataSource = builder.DataSource;
        }

        return string.IsNullOrWhiteSpace(dataSource) ||
               GemSpoolPathValidator.IsInMemoryPath(dataSource);
    }

    public static async Task<long> CountMessagesAsync(SqliteConnection conn, DbTransaction tx, CancellationToken ct)
    {
        SqliteCommand cmd = conn.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.CommandText = "SELECT COUNT(*) FROM SpoolMessages;";
            object? scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return scalar is long value ? value : Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
        }
    }

    public static async Task InsertMessageAsync(
        SqliteConnection conn,
        DbTransaction tx,
        byte stream,
        byte function,
        bool replyExpected,
        byte[] payload,
        long utcTicks,
        CancellationToken ct)
    {
        SqliteCommand cmd = conn.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.CommandText = """
                INSERT INTO SpoolMessages (Stream, Function, ReplyExpected, Body, EnqueuedUtcTicks)
                VALUES (@stream, @function, @replyExpected, @body, @ticks);
                """;
            cmd.Parameters.AddWithValue("@stream", (long)stream);
            cmd.Parameters.AddWithValue("@function", (long)function);
            cmd.Parameters.AddWithValue("@replyExpected", replyExpected ? 1L : 0L);
            SqliteParameter bodyParam = cmd.Parameters.Add("@body", SqliteType.Blob);
            bodyParam.Value = payload;
            cmd.Parameters.AddWithValue("@ticks", utcTicks);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    public static async Task<IReadOnlyList<GemSpoolRecord>> PeekBatchAsync(
        SqliteConnection conn,
        int maxCount,
        CancellationToken ct)
    {
        SqliteCommand cmd = conn.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.CommandText = "SELECT Id, Stream, Function, ReplyExpected, Body, EnqueuedUtcTicks FROM SpoolMessages ORDER BY Id ASC LIMIT @limit;";
            cmd.Parameters.AddWithValue("@limit", maxCount);

            var records = new List<GemSpoolRecord>();
            SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    long id = reader.GetInt64(0);
                    byte stream = (byte)reader.GetInt64(1);
                    byte function = (byte)reader.GetInt64(2);
                    bool replyExpected = reader.GetInt64(3) != 0;
                    byte[] body = await reader.GetFieldValueAsync<byte[]>(4, ct).ConfigureAwait(false);
                    long ticks = reader.GetInt64(5);
                    records.Add(new GemSpoolRecord(
                        id,
                        stream,
                        function,
                        body,
                        new DateTimeOffset(ticks, TimeSpan.Zero),
                        replyExpected));
                }
            }

            return records;
        }
    }

    public static async Task<GemSpoolStats> ReadStatsAsync(SqliteConnection conn, CancellationToken ct)
    {
        long count = 0;
        DateTimeOffset? oldestUtc = null;
        SqliteCommand boundsCmd = conn.CreateCommand();
        await using (boundsCmd.ConfigureAwait(false))
        {
            boundsCmd.CommandText = "SELECT COUNT(*), MIN(EnqueuedUtcTicks) FROM SpoolMessages;";
            SqliteDataReader reader = await boundsCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                if (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    count = reader.GetInt64(0);
                    if (!await reader.IsDBNullAsync(1, ct).ConfigureAwait(false))
                    {
                        oldestUtc = new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero);
                    }
                }
            }
        }

        long enqueued = 0;
        long transmitted = 0;
        long dropped = 0;
        SqliteCommand metaCmd = conn.CreateCommand();
        await using (metaCmd.ConfigureAwait(false))
        {
            metaCmd.CommandText = "SELECT TotalEnqueued, TotalTransmitted, TotalDropped FROM SpoolMetadata WHERE Id = 1;";
            SqliteDataReader reader = await metaCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                if (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    enqueued = reader.GetInt64(0);
                    transmitted = reader.GetInt64(1);
                    dropped = reader.GetInt64(2);
                }
            }
        }

        return new GemSpoolStats(count, enqueued, transmitted, dropped, oldestUtc);
    }

    public static async Task<int> DeleteOldestAsync(
        SqliteConnection conn,
        DbTransaction tx,
        long limit,
        CancellationToken ct)
    {
        SqliteCommand cmd = conn.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.CommandText = "DELETE FROM SpoolMessages WHERE Id IN (SELECT Id FROM SpoolMessages ORDER BY Id ASC LIMIT @limit);";
            cmd.Parameters.AddWithValue("@limit", limit);
            return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    public static async Task<int> DeleteUpToAsync(
        SqliteConnection conn,
        DbTransaction tx,
        long maxSequenceId,
        CancellationToken ct)
    {
        SqliteCommand cmd = conn.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.CommandText = "DELETE FROM SpoolMessages WHERE Id <= @maxId;";
            cmd.Parameters.AddWithValue("@maxId", maxSequenceId);
            return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    public static async Task IncrementCounterAsync(
        SqliteConnection conn,
        DbTransaction tx,
        string sql,
        long delta,
        CancellationToken ct)
    {
        SqliteCommand cmd = conn.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@delta", delta);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    public static async Task ExecuteNonQueryAsync(
        SqliteConnection conn,
        DbTransaction? tx,
        string sql,
        CancellationToken ct)
    {
        SqliteCommand cmd = conn.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.Transaction = tx as SqliteTransaction;
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    public static string BuildConnectionString(string databasePath)
        => new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ConnectionString;
}
