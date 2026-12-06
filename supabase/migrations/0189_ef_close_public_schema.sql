-- ef-scripted: 20261206230038_ClosePublicSchema
-- Written by `npm run ef:script` from api/src/RollForBrew.Api/Data/Migrations/20261206230038_ClosePublicSchema.cs.
-- DO NOT EDIT: change the EF migration and re-run the script (docs/port/ef-migrations.md).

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

INSERT INTO rfb_ef."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261206230038_ClosePublicSchema', '10.0.4');
