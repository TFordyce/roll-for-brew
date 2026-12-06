# EF migrations (#569, ADR 0012)

EF Core authors every schema change. Supabase still runs every migration: each EF migration is scripted into the next numbered `supabase/migrations` file, which the Supabase GitHub integration deploys on merge, as before. There is still one runner and one path to the schema.

## The pieces

| Path | What it is | Who writes it |
|---|---|---|
| `api/src/RollForBrew.Api/Data/Schema/` | The EF model of every `public` table and view, scaffolded | `npm run ef:scaffold` only. Never hand-edit it. |
| `api/src/RollForBrew.Api/Data/RfbDbContext.cs` | Corrections the scaffold can't express: defaults equal to the CLR default, `NULLS NOT DISTINCT`, no foreign-key-index convention. Also the history-table location. | Hand-written |
| `api/src/RollForBrew.Api/Data/Migrations/` | EF migrations, plus the model snapshot | `dotnet ef migrations add`, then you edit `Up()`/`Down()` |
| `supabase/migrations/NNNN_ef_<name>.sql` | The SQL for one EF migration. Its first line is `-- ef-scripted: <MigrationId>`. | `npm run ef:script` only |
| `rfb_ef."__EFMigrationsHistory"` | Which EF migrations are applied. It lives outside `public`, so PostgREST never exposes it, and no API role has a grant on it. | The scripted SQL |

## The baseline

`20261204073829_Baseline` is the empty baseline. The tables already exist, so its `Up()` creates nothing. It only revokes everything on `rfb_ef` from the API roles. `0183_ef_baseline.sql` creates `rfb_ef` and the history table, then inserts the baseline row. The Supabase deploy is what marks the baseline applied, so nothing needs running by hand on hosted.

## Changing the schema

1. Change the model. A new table or column goes in `RfbDbContext.cs` (`OnModelCreatingPartial`) plus an entity class outside `Data/Schema/`. For a change to a scaffolded table, configure it in `OnModelCreatingPartial`; it is folded into the scaffold at step 5.
2. `dotnet tool run dotnet-ef migrations add <Name> --project api/src/RollForBrew.Api --output-dir Data/Migrations` (run `dotnet tool restore` once first).
3. Anything EF doesn't model goes in that migration as `migrationBuilder.Sql(...)`: RLS and policies, grants and revokes, the `supabase_realtime` publication, foreign keys into `auth.users`, check constraints, triggers, functions (a change to a surviving function is a full `create or replace function`), views, and data changes.
4. `npm run ef:script` writes `supabase/migrations/<next>_ef_<name>.sql`. Re-running it for the same migration rewrites that file and keeps its number. If another PR takes the number first, rebase, delete your file and re-run.
5. After the migration file exists, run `npm run ef:scaffold` to refresh `Data/Schema/` from a throwaway `postgres:17` built from all migrations. It never uses the live database or the shared local Supabase stack, and it needs Docker. Then delete the step-1 entity classes and configuration that the scaffold now carries, so that no table is mapped twice.
6. `dotnet test api/RollForBrew.sln -c Release --filter Category=EfModel` must pass.

## What CI checks

- `npm run verify:migrations` (the `ts` job) runs `scripts/check-migration-headers.mjs`. Any migration numbered above `0182` must start with `-- ef-scripted: `. There is no other source: the `db/sql` function pipeline (`build:migrations`, `-- GENERATED FROM db/sql/functions/`) folded into EF at #664. Its last generated migrations stay as they were committed.
- The `ef-model` job runs `Category=EfModel`:
  - `HasPendingModelChanges()` is false, so no model change lacks a migration.
  - Each EF migration's committed SQL equals what EF scripts now, and no scripted file lacks its migration.
  - A Testcontainers database built from all migrations has every EF migration applied in `rfb_ef`, and `anon`, `authenticated`, `service_role` and `rfb_api` cannot use that schema.
  - The drift check: a database built from the EF model alone has the same `public` tables as the one the migrations build, column for column (type, nullability, default, identity), with the same primary keys, in-schema foreign keys and indexes. EF doesn't model the things in step 3, so they are not compared, and a unique constraint is compared as its unique index.

- The `dotnet` job runs `PublicSchemaClosedTests` (#666, ADR 0013) on a database built from all migrations. The harness grants new `public` objects to the API key roles, as Supabase does. The job fails if `anon` or `authenticated` hold any privilege on a `public` table, view, sequence or function. It also fails if any policy exists in `public`, if a table has RLS off, or if a new object `postgres` creates would be exposed by default. A new table therefore needs no revokes of its own. A new function needs an explicit `grant execute` to whoever calls it (`rfb_api`, or `supabase_auth_admin` for an Auth hook), because nobody gets execute by default.

## Data access

`RoomStore` is still the only way in (ADR 0012). The Filler rules use the scaffolded entities through `StoreSession.Db`. The core-table commands, loaders and persister keep their raw Npgsql statements; Tom decided this at #569. `RoundTripCountTests` pins the round trips per request.
