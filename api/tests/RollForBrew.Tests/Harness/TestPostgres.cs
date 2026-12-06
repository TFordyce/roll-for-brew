using Npgsql;
using Testcontainers.PostgreSql;

namespace RollForBrew.Tests.Harness;

public static class TestPostgres
{
    public const string ApiRolePassword = "rfb_api_test_pw";
    private const string Template = "rfb_template";

    private static readonly Lazy<Task<State>> Shared = new(Start);
    private static readonly SemaphoreSlim CloneLock = new(1, 1);
    private static int _counter;

    private sealed record State(PostgreSqlContainer Container, NpgsqlConnectionStringBuilder Admin);

    public static async Task<TestDatabase> CreateDatabase()
    {
        var s = await Shared.Value;
        var name = $"t_{Interlocked.Increment(ref _counter)}_{Guid.NewGuid():N}"[..30];
        await CloneLock.WaitAsync();
        try
        {
            await using var conn = new NpgsqlConnection(s.Admin.ConnectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"create database \"{name}\" template {Template}", conn);
            await cmd.ExecuteNonQueryAsync();
        }
        finally { CloneLock.Release(); }
        return new TestDatabase(s.Admin, name);
    }

    /// <summary>A database with nothing in it: no stubs and no migrations.</summary>
    public static async Task<TestDatabase> CreateEmptyDatabase()
    {
        var s = await Shared.Value;
        var name = $"e_{Interlocked.Increment(ref _counter)}_{Guid.NewGuid():N}"[..30];
        await using var conn = new NpgsqlConnection(s.Admin.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"create database \"{name}\"", conn);
        await cmd.ExecuteNonQueryAsync();
        return new TestDatabase(s.Admin, name);
    }

    private static async Task<State> Start()
    {
        var container = new PostgreSqlBuilder("postgres:17").Build();
        await container.StartAsync();
        var admin = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Pooling = false, Database = "postgres" };

        await using (var conn = new NpgsqlConnection(admin.ConnectionString))
        {
            await conn.OpenAsync();
            await Exec(conn, $"create database {Template}");
        }

        var tpl = new NpgsqlConnectionStringBuilder(admin.ConnectionString) { Database = Template };
        await using (var conn = new NpgsqlConnection(tpl.ConnectionString))
        {
            await conn.OpenAsync();
            await Exec(conn, SupabaseStubs.Sql);
            foreach (var file in Directory.GetFiles(FindMigrationsDir(), "*.sql").OrderBy(Path.GetFileName, StringComparer.Ordinal))
                await Exec(conn, await File.ReadAllTextAsync(file), Path.GetFileName(file));
            await Exec(conn, $"alter role rfb_api password '{ApiRolePassword}'");
        }
        return new State(container, admin);
    }

    private static async Task Exec(NpgsqlConnection conn, string sql, string? label = null)
    {
        try
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"Template setup failed in {label ?? "stubs"}: {e.Message}", e);
        }
    }

    private static string FindMigrationsDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "supabase", "migrations");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("supabase/migrations not found above " + AppContext.BaseDirectory);
    }
}

public sealed class TestDatabase(NpgsqlConnectionStringBuilder admin, string name) : IAsyncDisposable
{
    public string Name { get; } = name;

    public string AdminConnectionString =>
        new NpgsqlConnectionStringBuilder(admin.ConnectionString) { Database = Name }.ConnectionString;

    public string ApiConnectionString =>
        new NpgsqlConnectionStringBuilder(admin.ConnectionString)
        {
            Database = Name,
            Username = "rfb_api",
            Password = TestPostgres.ApiRolePassword,
        }.ConnectionString;

    /// <summary>Runs SQL as the user would through PostgREST: their claims set, committed at the end.</summary>
    public async Task<T> AsCaller<T>(TestUser u, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work)
    {
        await using var conn = new NpgsqlConnection(AdminConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var set = new NpgsqlCommand("select set_config('request.jwt.claims', @c, true)", conn, tx))
        {
            set.Parameters.AddWithValue("c", u.ClaimsJson);
            await set.ExecuteNonQueryAsync();
        }
        var result = await work(conn, tx);
        await tx.CommitAsync();
        return result;
    }

    public async Task Execute(string sql)
    {
        await using var conn = new NpgsqlConnection(AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<T?> Scalar<T>(string sql)
    {
        await using var conn = new NpgsqlConnection(AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        var v = await cmd.ExecuteScalarAsync();
        return v is null or DBNull ? default : (T)v;
    }

    public async Task<TestUser> AddUser(string googleSub, bool admin = false)
    {
        var id = Guid.NewGuid();
        await Execute($$"""
            insert into auth.users (id, email, raw_user_meta_data)
            values ('{{id}}', '{{googleSub}}@example.test', '{"sub":"{{googleSub}}","full_name":"{{googleSub}}"}');
            """);
        if (admin) await Execute($"update public.players set is_admin = true where id = '{googleSub}'");
        return new TestUser(id, googleSub);
    }

    /// <summary>A copy of this database as it stands, to run two engines from identical rows (#672 parity).</summary>
    public async Task<TestDatabase> Clone()
    {
        var name = $"c_{Guid.NewGuid():N}"[..30];
        await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(admin.ConnectionString) { Database = "postgres" }.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"create database \"{name}\" template \"{Name}\"", conn);
        await cmd.ExecuteNonQueryAsync();
        return new TestDatabase(admin, name);
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }
}

public sealed record TestUser(Guid AuthId, string PlayerId)
{
    /// <summary>The claims a Supabase access token carries for this user: the auth id as <c>sub</c>,
    /// and the Google sub (the player id) in <c>user_metadata</c>.</summary>
    public string ClaimsJson => $$$"""{"sub":"{{{AuthId}}}","role":"authenticated","user_metadata":{"sub":"{{{PlayerId}}}"}}""";

    public RollForBrew.Api.Auth.Caller Caller => new(AuthId.ToString(), ClaimsJson);
}
