namespace Kable.Gem.Spooling;

using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Microsoft.Data.Sqlite;

internal static class SqliteSpoolTransactions
{
    public static async Task<bool> EnqueueWithPolicyAsync(
        SqliteConnection connection,
        byte stream,
        byte function,
        bool replyExpected,
        byte[] payload,
        int maxSpoolCount,
        GemSpoolFullPolicy fullPolicy,
        long utcTicks,
        CancellationToken ct)
    {
        DbTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (tx.ConfigureAwait(false))
        {
            long count = await SqliteSpoolSql.CountMessagesAsync(connection, tx, ct).ConfigureAwait(false);
            if (count >= maxSpoolCount)
            {
                if (fullPolicy == GemSpoolFullPolicy.DiscardNew)
                {
                    await SqliteSpoolSql.ExecuteNonQueryAsync(
                        connection,
                        tx,
                        "UPDATE SpoolMetadata SET TotalDropped = TotalDropped + 1 WHERE Id = 1;",
                        ct).ConfigureAwait(false);
                    await tx.CommitAsync(ct).ConfigureAwait(false);
                    return false;
                }

                int evicted = await SqliteSpoolSql.DeleteOldestAsync(
                    connection,
                    tx,
                    count - maxSpoolCount + 1,
                    ct).ConfigureAwait(false);
                if (evicted > 0)
                {
                    await SqliteSpoolSql.IncrementCounterAsync(
                        connection,
                        tx,
                        "UPDATE SpoolMetadata SET TotalDropped = TotalDropped + @delta WHERE Id = 1;",
                        evicted,
                        ct).ConfigureAwait(false);
                }
            }

            await SqliteSpoolSql.InsertMessageAsync(connection, tx, stream, function, replyExpected, payload, utcTicks, ct)
                .ConfigureAwait(false);
            await SqliteSpoolSql.ExecuteNonQueryAsync(
                connection,
                tx,
                "UPDATE SpoolMetadata SET TotalEnqueued = TotalEnqueued + 1 WHERE Id = 1;",
                ct).ConfigureAwait(false);

            await tx.CommitAsync(ct).ConfigureAwait(false);
            return true;
        }
    }

    public static async Task DeleteUpToAndCheckpointAsync(
        SqliteConnection connection,
        long maxSequenceId,
        CancellationToken ct)
    {
        long remaining;
        DbTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (tx.ConfigureAwait(false))
        {
            int deleted = await SqliteSpoolSql.DeleteUpToAsync(connection, tx, maxSequenceId, ct).ConfigureAwait(false);
            if (deleted > 0)
            {
                await SqliteSpoolSql.IncrementCounterAsync(
                    connection,
                    tx,
                    "UPDATE SpoolMetadata SET TotalTransmitted = TotalTransmitted + @delta WHERE Id = 1;",
                    deleted,
                    ct).ConfigureAwait(false);
            }

            remaining = await SqliteSpoolSql.CountMessagesAsync(connection, tx, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        if (remaining == 0)
        {
            await SqliteSpoolSql.CheckpointTruncateAsync(connection, ct).ConfigureAwait(false);
        }
    }

    public static async Task PurgeAndCheckpointAsync(SqliteConnection connection, CancellationToken ct)
    {
        await SqliteSpoolSql.ExecuteNonQueryAsync(connection, tx: null, "DELETE FROM SpoolMessages;", ct)
            .ConfigureAwait(false);
        await SqliteSpoolSql.CheckpointTruncateAsync(connection, ct).ConfigureAwait(false);
    }
}
