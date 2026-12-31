using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;

namespace Pse.Shared;

/// <summary>Applies the numbered SQL files in order, as the owner role. An applied file must never change.</summary>
public static class Migrator
{
    public static async Task<int> MigrateAsync(string ownerConnectionString, string appPassword, CancellationToken ct = default)
    {
        ownerConnectionString = new NpgsqlConnectionStringBuilder(ownerConnectionString) { Pooling = false }.ConnectionString;
        await EnsureAppRoleAsync(ownerConnectionString, appPassword);
        await using var c = new NpgsqlConnection(ownerConnectionString);
        await c.OpenAsync(ct);
        await c.ExecuteAsync("select pg_advisory_lock(727001)"); // released when the connection closes
        await c.ExecuteAsync("do $$ begin execute format('grant connect on database %I to pse_app', current_database()); end $$");
        await c.ExecuteAsync("create table if not exists public.schema_migration (name text primary key, checksum text not null, applied_at timestamptz not null default now())");
        var applied = (await c.QueryAsync<(string Name, string Checksum)>("select name, checksum from public.schema_migration")).ToDictionary(x => x.Name, x => x.Checksum);
        var count = 0;
        foreach (var (name, sql) in Scripts())
        {
            var checksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sql.ReplaceLineEndings("\n"))));
            if (applied.TryGetValue(name, out var old))
            {
                if (old != checksum) throw new InvalidOperationException($"Migration {name} changed after it was applied. Add a new migration instead.");
                continue;
            }
            await using var tx = await c.BeginTransactionAsync(ct);
            // No Dapper here: the files contain '@' and ':' that must reach PostgreSQL untouched.
            await using (var command = new NpgsqlCommand(sql, c, tx)) await command.ExecuteNonQueryAsync(ct);
            await c.ExecuteAsync("insert into public.schema_migration (name, checksum) values (@name, @checksum)", new { name, checksum }, tx);
            await tx.CommitAsync(ct);
            count++;
        }
        return count;
    }

    /// <summary>Whether the newest migration this build knows has been applied. A later release may have added more.</summary>
    public static Task<bool> IsCurrentAsync(Db db, CancellationToken ct = default) =>
        db.SingleOrDefaultAsync<bool>("select exists (select 1 from public.schema_migration where name = @Newest)", new { Newest = Newest.Value }, ct);
    private static readonly Lazy<string> Newest = new(() => Scripts().Last().Name);

    /// <summary>
    /// Roles belong to the whole server while advisory locks belong to one database, so two databases that migrate at the same
    /// moment can collide here. The loser tries again on a new connection: Npgsql drops one that saw an internal error.
    /// </summary>
    private static async Task EnsureAppRoleAsync(string ownerConnectionString, string password)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var c = new NpgsqlConnection(ownerConnectionString);
            await c.OpenAsync();
            var quoted = await c.ExecuteScalarAsync<string>("select quote_literal(@password)", new { password });
            var exists = await c.ExecuteScalarAsync<bool>("select exists (select 1 from pg_roles where rolname = 'pse_app')");
            try
            {
                await c.ExecuteAsync(exists ? $"alter role pse_app password {quoted}" : $"create role pse_app login nocreatedb nocreaterole password {quoted}");
                return;
            }
            catch (PostgresException e) when (attempt < 10 && e.SqlState is "42710" or "23505" or "XX000") { await Task.Delay(Random.Shared.Next(20, 100)); }
        }
    }

    private static IEnumerable<(string Name, string Sql)> Scripts()
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith("migrations/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            yield return (resource["migrations/".Length..], reader.ReadToEnd());
        }
    }
}
