using Npgsql;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>
/// #666 (ADR 0013): PostgREST is closed. <c>anon</c> and <c>authenticated</c> hold nothing in <c>public</c>, no policy
/// exists there, and RLS stays enabled on every table, so a grant restored by mistake still reads nothing. The
/// harness stubs grant new <c>public</c> objects to the API key roles the way Supabase does, so this sees what hosted
/// would, not only what the migrations grant themselves.
/// </summary>
public class PublicSchemaClosedTests : IAsyncLifetime
{
    private static readonly string[] ClosedRoles = ["anon", "authenticated"];
    private TestDatabase _db = null!;

    public async Task InitializeAsync() => _db = await TestPostgres.CreateDatabase();
    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    private Task<string?> Leftovers(string sql) => _db.Scalar<string>(sql);

    [Theory]
    [InlineData("anon")]
    [InlineData("authenticated")]
    public async Task The_role_holds_no_privilege_on_any_public_table_view_or_sequence(string role)
    {
        Assert.Null(await Leftovers($"""
            select string_agg(c.oid::regclass::text, ', ' order by c.relname)
              from pg_class c
             where c.relnamespace = 'public'::regnamespace
               and ((c.relkind in ('r', 'p', 'v', 'm', 'f')
                      and has_table_privilege('{role}', c.oid, 'select,insert,update,delete,truncate,references,trigger,maintain'))
                 or (c.relkind = 'S' and has_sequence_privilege('{role}', c.oid, 'usage,select,update')))
            """));
    }

    [Theory]
    [InlineData("anon")]
    [InlineData("authenticated")]
    public async Task The_role_can_execute_no_public_function(string role)
    {
        Assert.Null(await Leftovers($"""
            select string_agg(p.oid::regprocedure::text, ', ' order by p.proname)
              from pg_proc p
             where p.pronamespace = 'public'::regnamespace and has_function_privilege('{role}', p.oid, 'execute')
            """));
    }

    [Fact]
    public async Task No_role_is_granted_anything_in_public_through_an_acl_entry()
    {
        // has_*_privilege above covers inheritance and PUBLIC. This names the raw ACL entries too, so a grant to
        // either role is caught even on a privilege the checks above don't list.
        Assert.Null(await Leftovers("""
            select string_agg(format('%s on %s', a.grantee::regrole, c.oid::regclass), ', ')
              from pg_class c, aclexplode(c.relacl) a
             where c.relnamespace = 'public'::regnamespace
               and a.grantee in (0, 'anon'::regrole, 'authenticated'::regrole)
            """));
        Assert.Null(await Leftovers("""
            select string_agg(format('%s on %s', a.grantee::regrole, p.oid::regprocedure), ', ')
              from pg_proc p, aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
             where p.pronamespace = 'public'::regnamespace
               and a.grantee in (0, 'anon'::regrole, 'authenticated'::regrole)
            """));
    }

    [Fact]
    public async Task No_policy_exists_in_public_and_every_table_keeps_rls_on()
    {
        Assert.Null(await Leftovers("""
            select string_agg(format('%s on %s', policyname, tablename), ', ') from pg_policies where schemaname = 'public'
            """));
        Assert.Null(await Leftovers("""
            select string_agg(relname, ', ') from pg_class
             where relnamespace = 'public'::regnamespace and relkind in ('r', 'p') and not relrowsecurity
            """));
    }

    /// <summary>A table, sequence and function created later by <c>postgres</c> (the migration role) reach neither
    /// role, nor PUBLIC. Created and rolled back in one transaction.</summary>
    [Fact]
    public async Task New_public_objects_are_not_exposed_by_default()
    {
        await using var conn = new NpgsqlConnection(_db.AdminConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var create = new NpgsqlCommand("""
            create table public.probe_666 (id int);
            create sequence public.probe_666_seq;
            create function public.probe_666_fn() returns int language sql as 'select 1';
            """, conn, tx))
            await create.ExecuteNonQueryAsync();

        foreach (var role in ClosedRoles)
        {
            // has_*_privilege counts PUBLIC too, since every role inherits it.
            await using var cmd = new NpgsqlCommand($"""
                select has_table_privilege('{role}', 'public.probe_666', 'select,insert,update,delete,truncate,references,trigger,maintain')
                    or has_sequence_privilege('{role}', 'public.probe_666_seq', 'usage,select,update')
                    or has_function_privilege('{role}', 'public.probe_666_fn()', 'execute')
                """, conn, tx);
            Assert.False((bool)(await cmd.ExecuteScalarAsync())!, $"{role} is granted a new public object by default");
        }
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task The_roles_that_still_need_public_keep_their_grants()
    {
        // rfb_api: DML on every table and view, and the broadcast wrapper.
        Assert.Null(await Leftovers("""
            select string_agg(relname, ', ') from pg_class
             where relnamespace = 'public'::regnamespace and relkind in ('r', 'p', 'v')
               and not has_table_privilege('rfb_api', oid, 'select')
            """));
        Assert.True(await _db.Scalar<bool>("select has_function_privilege('rfb_api', 'public.rfb_broadcast(text, text, jsonb)', 'execute')"));
        Assert.True(await _db.Scalar<bool>("select has_sequence_privilege('rfb_api', 'public.spell_casts_seq_seq', 'usage')"));

        // Supabase Auth calls the two hooks as supabase_auth_admin.
        Assert.True(await _db.Scalar<bool>("select has_function_privilege('supabase_auth_admin', 'public.check_whitelist_before_user_created(jsonb)', 'execute')"));
        Assert.True(await _db.Scalar<bool>("select has_function_privilege('supabase_auth_admin', 'public.enforce_whitelist_on_access_token(jsonb)', 'execute')"));

        // service_role keeps its table grants.
        Assert.True(await _db.Scalar<bool>("select has_table_privilege('service_role', 'public.whitelist', 'select,insert,delete')"));
    }
}
