using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RollForBrew.Api.Data.Migrations
{
    /// <summary>
    /// Issue #666 (#570d, spec #533, ADR 0013): close <c>public</c> to <c>anon</c> and <c>authenticated</c>. Since #672 the
    /// browser uses only <c>supabase.auth</c> and realtime broadcast, and every read and write goes through the C# API as
    /// <c>rfb_api</c>. So nothing needs PostgREST access to <c>public</c> as a signed-in or anonymous caller any more.
    ///
    /// <list type="bullet">
    /// <item>Drops every policy in <c>public</c> (13 select policies at 0188). RLS stays enabled on every table, so
    /// <c>anon</c> and <c>authenticated</c> are denied by default even if a grant comes back by mistake.</item>
    /// <item>Revokes everything <c>anon</c>, <c>authenticated</c> and <c>PUBLIC</c> hold on every table, view and
    /// sequence in <c>public</c>, and <c>execute</c> on every function. <c>upsert_player_from_auth_user</c> still had
    /// the built-in PUBLIC execute. It runs only as a trigger, and Postgres doesn't check execute when a trigger fires.</item>
    /// <item>Revokes the same from the default privileges <c>postgres</c> applies to new objects in <c>public</c>,
    /// and PUBLIC execute on every new function <c>postgres</c> creates. That one is a built-in default, which a
    /// per-schema entry can't revoke, so it has no schema.
    /// Supabase's own defaults for objects <c>supabase_admin</c> creates are out of reach for <c>postgres</c>, and no
    /// migration creates objects as <c>supabase_admin</c>.</item>
    /// <item>Fails the migration if <c>anon</c> or <c>authenticated</c> can still use any <c>public</c> table, view,
    /// sequence or function, or if any policy is left. On hosted, that catches a grant made by another grantor,
    /// which <c>postgres</c> can't revoke.</item>
    /// </list>
    ///
    /// Untouched: <c>rfb_api</c> (DML, sequences, <c>rfb_broadcast</c>), <c>service_role</c>,
    /// <c>supabase_auth_admin</c> (the two Auth hooks), and schema <c>usage</c> on <c>public</c>, which gives no
    /// access to any object by itself. CI pins all of this in <c>PublicSchemaClosedTests</c>.
    ///
    /// Down is empty: the grants and policies are not restored. Revert to 0188 by hand if needed.
    /// </summary>
    public partial class ClosePublicSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                do $$
                declare
                  pol record;
                begin
                  for pol in select policyname, tablename from pg_policies where schemaname = 'public'
                  loop
                    execute format('drop policy %I on public.%I', pol.policyname, pol.tablename);
                  end loop;
                end
                $$;

                revoke all on all tables in schema public from public, anon, authenticated;
                revoke all on all sequences in schema public from public, anon, authenticated;
                revoke all on all functions in schema public from public, anon, authenticated;

                alter default privileges for role postgres in schema public
                  revoke all on tables from public, anon, authenticated;
                alter default privileges for role postgres in schema public
                  revoke all on sequences from public, anon, authenticated;
                alter default privileges for role postgres in schema public
                  revoke all on functions from public, anon, authenticated;
                -- PUBLIC execute on new functions is a built-in default, and a per-schema entry can't take a
                -- built-in default away, so this one has no schema.
                alter default privileges for role postgres revoke execute on functions from public;

                do $$
                declare
                  leftover text;
                begin
                  select string_agg(format('%s %s', r.rolname, c.oid::regclass), ', ')
                    into leftover
                    from pg_class c
                    cross join (values ('anon'), ('authenticated')) r(rolname)
                   where c.relnamespace = 'public'::regnamespace
                     and (
                       (c.relkind in ('r', 'p', 'v', 'm', 'f')
                         and has_table_privilege(r.rolname, c.oid, 'select,insert,update,delete,truncate,references,trigger'))
                       or (c.relkind = 'S' and has_sequence_privilege(r.rolname, c.oid, 'usage,select,update'))
                     );
                  if leftover is not null then
                    raise exception 'public is not closed: still granted %', leftover;
                  end if;

                  select string_agg(format('%s %s', r.rolname, p.oid::regprocedure), ', ')
                    into leftover
                    from pg_proc p
                    cross join (values ('anon'), ('authenticated')) r(rolname)
                   where p.pronamespace = 'public'::regnamespace
                     and has_function_privilege(r.rolname, p.oid, 'execute');
                  if leftover is not null then
                    raise exception 'public is not closed: execute still held by %', leftover;
                  end if;

                  if exists (select 1 from pg_policies where schemaname = 'public') then
                    raise exception 'public is not closed: a policy is left';
                  end if;
                end
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
