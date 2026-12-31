using Dapper;
using Npgsql;

namespace Pse.Shared;

/// <summary>Owns the connection pool and the one way to run a transaction.</summary>
public sealed class Db(NpgsqlDataSource source) : IAsyncDisposable
{
    static Db() => DefaultTypeMap.MatchNamesWithUnderscores = true;

    public static Db Create(string connectionString)
    {
        var builder = new NpgsqlDataSourceBuilder(connectionString);
        builder.ConnectionStringBuilder.Timezone = "UTC";
        // By default a connection is wiped each time it returns to the pool (DISCARD ALL), which also throws away the plans
        // PL/pgSQL keeps for ledger.post_journal. Planning them again for every journal was the largest single cost under load.
        // Nothing here leaves state on a connection: no SET, no temporary tables, and only transaction-level advisory locks.
        builder.ConnectionStringBuilder.NoResetOnClose = true;
        builder.ConnectionStringBuilder.MaxAutoPrepare = 200;
        return new Db(builder.Build());
    }

    public ValueTask<NpgsqlConnection> OpenAsync(CancellationToken ct = default) => source.OpenConnectionAsync(ct);

    /// <summary>
    /// Runs <paramref name="work"/> in one READ COMMITTED transaction. The code relies on row locks and
    /// constraints rather than SERIALIZABLE, so only deadlocks, serialization failures and outdated plans are retried.
    /// Never call an external service inside.
    /// </summary>
    public Task<T> InTransactionAsync<T>(Func<NpgsqlConnection, Task<T>> work, CancellationToken ct = default) => RetryAsync(async c =>
    {
        await using var transaction = await c.BeginTransactionAsync(ct);
        var result = await work(c);
        await transaction.CommitAsync(ct);
        return result;
    }, ct);

    public Task InTransactionAsync(Func<NpgsqlConnection, Task> work, CancellationToken ct = default) =>
        InTransactionAsync(async c => { await work(c); return true; }, ct);

    public Task<List<T>> QueryAsync<T>(string sql, object? args = null, CancellationToken ct = default) =>
        RetryAsync(async c => (await c.QueryAsync<T>(new CommandDefinition(sql, args, cancellationToken: ct))).AsList(), ct);

    public Task<T?> SingleOrDefaultAsync<T>(string sql, object? args = null, CancellationToken ct = default) =>
        RetryAsync(c => c.QuerySingleOrDefaultAsync<T>(new CommandDefinition(sql, args, cancellationToken: ct)), ct);

    public Task<int> ExecuteAsync(string sql, object? args = null, CancellationToken ct = default) =>
        RetryAsync(c => c.ExecuteAsync(new CommandDefinition(sql, args, cancellationToken: ct)), ct);

    /// <summary>In each of these cases PostgreSQL has rolled everything back, so running it again is safe.</summary>
    private async Task<T> RetryAsync<T>(Func<NpgsqlConnection, Task<T>> work, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var connection = await source.OpenConnectionAsync(ct);
                return await work(connection);
            }
            catch (PostgresException e) when (attempt < 4 && e.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.FeatureNotSupported)
            {
                // "Cached plan must not change result type": a migration changed a table under a prepared statement. New connections plan afresh.
                if (e.SqlState == PostgresErrorCodes.FeatureNotSupported) source.Clear();
                await Task.Delay(Random.Shared.Next(5, 25) * attempt, ct);
            }
        }
    }

    public ValueTask DisposeAsync() => source.DisposeAsync();
}
