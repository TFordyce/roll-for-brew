using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using RollForBrew.Api.Data;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>ADR 0012 after the consolidation (#569): EF authors every schema change, and
/// supabase/migrations still deploys it. These tests keep the three in step: the EF model,
/// the EF migrations, and the SQL the repo migrations actually build.</summary>
[Trait("Category", "EfModel")]
public class EfModelTests
{
    private static RfbDbContext Ctx(string connectionString = "Host=unused;Database=unused") =>
        new(new DbContextOptionsBuilder<RfbDbContext>().UseNpgsql(connectionString, RfbDbContext.Configure).Options);

    [Fact]
    public void The_model_has_no_change_without_a_migration()
    {
        using var db = Ctx();
        Assert.False(db.Database.HasPendingModelChanges(),
            "The EF model changed with no migration. Run `dotnet ef migrations add <Name>` and `npm run ef:script` (docs/port/ef-migrations.md).");
    }

    [Fact]
    public void Every_EF_migration_is_committed_as_its_scripted_supabase_migration()
    {
        using var db = Ctx();
        var migrator = db.GetService<IMigrator>();
        var ids = db.Database.GetMigrations().ToList();
        var scripted = ScriptedMigrations();

        for (var i = 0; i < ids.Count; i++)
        {
            Assert.True(scripted.TryGetValue(ids[i], out var committed),
                $"EF migration {ids[i]} has no supabase/migrations file. Run `npm run ef:script -- {ids[i]}`.");
            var expected = Norm(migrator.GenerateScript(i == 0 ? Migration.InitialDatabase : ids[i - 1], ids[i], MigrationsSqlGenerationOptions.NoTransactions));
            Assert.True(expected == committed,
                $"supabase/migrations for {ids[i]} differs from what EF scripts now. Re-run `npm run ef:script -- {ids[i]}`.\n--- EF scripts:\n{expected}\n--- committed:\n{committed}");
        }
        Assert.Empty(scripted.Keys.Except(ids));
    }

    [Fact]
    public async Task The_migrations_mark_every_EF_migration_applied()
    {
        await using var tdb = await TestPostgres.CreateDatabase();
        await using var db = Ctx(tdb.AdminConnectionString);
        Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync());
    }

    [Theory]
    [InlineData("anon")]
    [InlineData("authenticated")]
    [InlineData("service_role")]
    [InlineData("rfb_api")]
    public async Task The_history_schema_is_closed_to_the_API_roles(string role)
    {
        await using var tdb = await TestPostgres.CreateDatabase();
        Assert.False(await tdb.Scalar<bool>($"select has_schema_privilege('{role}', '{RfbDbContext.HistorySchema}', 'usage')"));
        Assert.False(await tdb.Scalar<bool>($"select has_table_privilege('{role}', '{RfbDbContext.HistorySchema}.\"__EFMigrationsHistory\"', 'select')"));
    }

    /// <summary>The drift check: a database built from the EF model alone must have the same
    /// public tables as the one the repo migrations build, column for column, with the same
    /// keys, foreign keys and indexes. What EF does not model is left out on purpose: check
    /// constraints, triggers, RLS and policies, grants, comments, functions, views, the realtime
    /// publication, and foreign keys into <c>auth</c>. Later migrations write those with
    /// migrationBuilder.Sql. A unique constraint is compared as its unique index, which is
    /// how EF maps it.</summary>
    [Fact]
    public async Task The_model_builds_the_schema_the_migrations_build()
    {
        await using var fromMigrations = await TestPostgres.CreateDatabase();
        await using var fromModel = await TestPostgres.CreateEmptyDatabase();
        using (var db = Ctx())
            await fromModel.Execute(db.Database.GenerateCreateScript());

        var want = await Catalog(fromMigrations.AdminConnectionString);
        var got = await Catalog(fromModel.AdminConnectionString);
        var missing = want.Except(got).ToList();
        var extra = got.Except(want).ToList();
        Assert.True(missing.Count == 0 && extra.Count == 0,
            "The EF model and the migrations disagree. Re-run `npm run ef:scaffold` after the migration lands, or fix the model.\n" +
            $"Only in the migrations:\n  {string.Join("\n  ", missing)}\nOnly in the EF model:\n  {string.Join("\n  ", extra)}");
    }

    private const string CatalogSql = """
        select 'column ' || c.relname || '.' || a.attname || ' ' || format_type(a.atttypid, a.atttypmod)
               || case when a.attnotnull then ' not null' else '' end
               || coalesce(' default ' || pg_get_expr(d.adbin, d.adrelid), '')
               || case a.attidentity when 'a' then ' identity always' when 'd' then ' identity by default' else '' end
               || case a.attgenerated when 's' then ' generated' else '' end
        from pg_attribute a
        join pg_class c on c.oid = a.attrelid
        left join pg_attrdef d on d.adrelid = a.attrelid and d.adnum = a.attnum
        where c.relnamespace = 'public'::regnamespace and c.relkind in ('r', 'p') and a.attnum > 0 and not a.attisdropped
        union all
        select 'constraint ' || c.relname || '.' || k.conname || ' ' || pg_get_constraintdef(k.oid)
        from pg_constraint k
        join pg_class c on c.oid = k.conrelid
        left join pg_class f on f.oid = k.confrelid
        where c.relnamespace = 'public'::regnamespace
          and (k.contype = 'p' or (k.contype = 'f' and f.relnamespace = 'public'::regnamespace))
        union all
        select 'index ' || indexdef from pg_indexes where schemaname = 'public'
        """;

    private static async Task<SortedSet<string>> Catalog(string connectionString)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(CatalogSql, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        var rows = new SortedSet<string>(StringComparer.Ordinal);
        while (await r.ReadAsync()) rows.Add(r.GetString(0));
        return rows;
    }

    private static string Norm(string sql) => sql.Replace("\r\n", "\n").TrimStart('﻿').Trim();

    /// <summary>Each ef-scripted migration's SQL, keyed by the EF migration id on its first
    /// line, with the comment header stripped.</summary>
    private static Dictionary<string, string> ScriptedMigrations()
    {
        var result = new Dictionary<string, string>();
        foreach (var file in Directory.GetFiles(MigrationsDir(), "*.sql"))
        {
            var text = Norm(File.ReadAllText(file));
            if (!text.StartsWith("-- ef-scripted: ", StringComparison.Ordinal)) continue;
            var id = text[16..text.IndexOf('\n')];
            var body = string.Join("\n", text.Split('\n').SkipWhile(l => l.StartsWith("--", StringComparison.Ordinal)));
            result.Add(id, Norm(body));
        }
        return result;
    }

    private static string MigrationsDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "supabase", "migrations");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("supabase/migrations not found above " + AppContext.BaseDirectory);
    }
}
