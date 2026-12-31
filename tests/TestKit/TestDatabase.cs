using Dapper;
using Npgsql;
using Pse.Ledger;
using Pse.Shared;

namespace Pse.Tests.TestKit;

/// <summary>A migrated PostgreSQL database of its own, copied from a template that is built once per test process.</summary>
public sealed class TestDatabase : IAsyncDisposable
{
    public const string AppPassword = "app-test-password";
    private static readonly string Server = Environment.GetEnvironmentVariable("PSE_TEST_PG") ?? "Host=localhost;Port=15433;Username=postgres;Password=postgres";
    private static readonly Lazy<Task<string>> Template = new(BuildTemplateAsync);

    public string Name { get; }
    public string OwnerConnection { get; }
    public string AppConnection { get; }
    /// <summary>Connected as pse_app, exactly like the running services.</summary>
    public Db App { get; }
    public Db Owner { get; }

    private TestDatabase(string name)
    {
        Name = name;
        OwnerConnection = For(name);
        AppConnection = new NpgsqlConnectionStringBuilder(For(name)) { Username = "pse_app", Password = AppPassword, MaxPoolSize = 40 }.ConnectionString;
        App = Db.Create(AppConnection);
        Owner = Db.Create(OwnerConnection);
    }

    public static async Task<TestDatabase> CreateAsync()
    {
        var name = $"pse_t_{Guid.NewGuid():N}";
        await AdminAsync($"create database {name} template {await Template.Value}");
        return new TestDatabase(name);
    }

    /// <summary>An empty database for a component that creates its own tables, such as the provider simulator.</summary>
    public static async Task<string> CreateEmptyAsync()
    {
        var name = $"pse_sim_{Guid.NewGuid():N}";
        await AdminAsync($"create database {name}");
        return For(name);
    }

    public async Task<List<InvariantResult>> VerifyAsync()
    {
        await using var c = await App.OpenAsync();
        return await Invariants.VerifyAsync(c);
    }

    public async Task AssertInvariantsAsync()
    {
        var results = await VerifyAsync();
        Assert.True(results.Count >= 28, "verify returned fewer checks than expected");
        Assert.All(results, r => Assert.True(r.Violations == 0, $"{r.Check}: {r.Violations} violation(s), e.g. {r.Sample}"));
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        await Owner.DisposeAsync();
        await DropAsync(OwnerConnection);
    }

    public static async Task DropAsync(string connection) =>
        await AdminAsync($"drop database if exists {new NpgsqlConnectionStringBuilder(connection).Database} with (force)");

    private static async Task<string> BuildTemplateAsync()
    {
        var name = $"pse_tpl_{Guid.NewGuid():N}";
        await AdminAsync($"create database {name}");
        // Unpooled: PostgreSQL refuses to copy a template that still has a session, even an idle one.
        await Migrator.MigrateAsync(new NpgsqlConnectionStringBuilder(For(name)) { Pooling = false }.ConnectionString, AppPassword);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { DropAsync(For(name)).Wait(5000); } catch { /* the container is thrown away anyway */ } };
        return name;
    }

    private static string For(string database) => new NpgsqlConnectionStringBuilder(Server) { Database = database, Pooling = database != "postgres", IncludeErrorDetail = true, MaxPoolSize = 20 }.ConnectionString;

    private static async Task AdminAsync(string sql)
    {
        await using var c = new NpgsqlConnection(For("postgres"));
        await c.OpenAsync();
        await c.ExecuteAsync(sql);
    }
}
