---
name: local-integration-tests
description: >-
  Run or troubleshoot Supabase integration tests under tests/integration/
  against local Docker containers. Use when running integration tests,
  starting, resetting, or stopping the local Supabase stack, or diagnosing
  auth hook and RLS test results.
---

# Local Supabase Integration Tests

Integration tests under `tests/integration/` run against a local Supabase Docker
stack (Postgres + Auth + Realtime) managed by `scripts/test-local.mjs`.

## Environment

The suite reads these from the environment or `.env.test` (see `.env.example`).
`npm run test:integration:local` sets the first four from `supabase status -o env`.

| Variable | Used for |
|---|---|
| `SUPABASE_TEST_URL`, `SUPABASE_TEST_PUBLISHABLE_KEY` | Auth sign-in and realtime, as the browser does |
| `SUPABASE_TEST_SECRET_KEY` | the Auth Admin API only (create, look up, delete users) |
| `TEST_DATABASE_URL` | direct Postgres as `postgres`: seeding and cleaning up `whitelist` and `players`. Local: `postgresql://postgres:postgres@127.0.0.1:54322/postgres` |
| `TEST_DATA_API` (optional) | `on` or `off`: which refusal `postgrest-closed.test.ts` must see |

If one is missing, the suites that need it are skipped silently.

**No PostgREST in the suite.** Seeds, reads and cleanup go through `testDb()` /
`whitelistEmail()` in `tests/integration/setup.ts`, never `admin.from(...)`, so the
suite runs with the Data API switched off (#667). Only `postgrest-closed.test.ts`
calls `/rest/v1`, to prove it refuses: `42501` with the Data API on, a
no-route/no-schema response (`503 PGRST002`, `406 PGRST106`, `404`) with it off.
Running against a test project with the Data API off is in
[docs/port/data-api-off-runbook.md](../../../docs/port/data-api-off-runbook.md).

## Prerequisites

- Docker Desktop installed and running.
- Supabase CLI available via devDependencies (`npx --no-install supabase`).

## Steps

1. Start the local stack (if not already running) and execute the integration suite:
   ```sh
   npm run test:integration:local
   ```
   Note: Docker and local loopback access may require running outside the
   terminal sandbox.
2. Manage stack state between runs as needed:
   - Reset database and re-apply migrations: `npm run supabase:reset`
   - Stop containers when finished: `npm run supabase:stop`
   - Local Supabase Studio (while running): `http://127.0.0.1:54323`

The stack is shared by every worktree (one `roll-for-brew` project). The suite
only adds and removes its own uniquely-named rows, so a plain run is safe. Check
nobody else is mid-run before `supabase:reset` or `supabase:stop`.

## Known behavior

Per [README.md](../../../README.md), `whitelist gate (auth hooks) > rejects a non-whitelisted identity outright`
fails against both local and hosted Supabase stacks because `auth.admin.createUser`
intentionally bypasses the Before User Created hook. Other whitelist-gate tests
(including token revocation via password sign-in) should pass.
