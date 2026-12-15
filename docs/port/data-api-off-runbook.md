# Data API off: test-project check (#667)

#667 switches off the Supabase Data API (PostgREST). Since #666 (migration 0189) nothing in the app uses it: the
browser calls only `supabase.auth` and realtime broadcast, and every game read and write goes through the C# API. This
runbook covers the check on a test project that #667 asks for before production is switched.

The smoke suite (`tests/integration/`) never calls `/rest/v1` for its own setup. Seeds and cleanup go over a direct
Postgres connection (`TEST_DATABASE_URL`), and the test secret key drives only the Auth Admin API. The one file that
does call PostgREST is `postgrest-closed.test.ts`, which proves it refuses everything. It accepts two outcomes:

| State | What PostgREST returns | Pin it with |
|---|---|---|
| Data API on (#666) | `42501` permission denied on every table, view, write and RPC | `TEST_DATA_API=on` |
| Data API off (#667) | no route to `public`: `503 PGRST002` (no exposed schemas), `406 PGRST106` or `404` | `TEST_DATA_API=off` |

With `TEST_DATA_API` unset it passes on either, but fails if one run sees both. The file prints which state it saw
(`postgrest-closed: PostgREST was off`).

## 1. Prepare the test project

Use a dedicated test project, never production.

1. Apply the migrations: `supabase link --project-ref <test-ref>` then `supabase db push`.
2. Configure the two Auth hooks as for production (README, "Auth: Google OAuth + whitelist gate", step 3).
3. Fill `.env.test` (see `.env.example`):
   ```sh
   SUPABASE_TEST_URL=https://<test-ref>.supabase.co
   SUPABASE_TEST_PUBLISHABLE_KEY=<sb_publishable_... key>
   SUPABASE_TEST_SECRET_KEY=<sb_secret_... key>
   # Project Settings -> Database -> Connection string -> Session pooler (port 5432), user postgres.<test-ref>
   TEST_DATABASE_URL=postgresql://postgres.<test-ref>:<db password>@aws-0-<region>.pooler.supabase.com:5432/postgres
   ```

## 2. Baseline with the Data API on

```sh
TEST_DATA_API=on npx vitest run tests/integration
```

Expect 4 files and 10 tests passing, with `postgrest-closed: PostgREST was closed`.

## 3. Switch the Data API off on the test project

Dashboard → Project Settings → Data API → turn off **Enable Data API**. Give it a minute to apply.

## 4. Run the suite with the Data API off

```sh
TEST_DATA_API=off npx vitest run tests/integration
```

Expect 4 files and 10 tests passing, with `postgrest-closed: PostgREST was off`. If postgrest-closed fails with
`expected 'other'`, the project answered with a shape this file doesn't recognise yet. The assertion message gives the
status, code and message. Add them to `OFF_STATUSES` / `OFF_CODES` if they clearly mean "no Data API".

## 5. Checklist to record on #667

Paste this into #667 and tick it off for the test project, then again for production after the switch.

```markdown
**Data API off — test project `<ref>`, <date>**
- [ ] Auth sign-up and sign-in: `whitelist-gate` passes (Before User Created hook rejects a non-whitelisted signUp;
      a whitelisted user is created; a password sign-in works, then fails once the email is removed from the whitelist)
- [ ] Players trigger: `players-upsert` passes (first login creates the `players` row keyed by Google sub; a later
      profile change updates it, no duplicate)
- [ ] Realtime broadcast: `realtime-broadcast` passes (one signed-in player's room-changed hint reaches another)
- [ ] PostgREST gone: `postgrest-closed` passes with `TEST_DATA_API=off` and prints `PostgREST was off`
- [ ] App smoke test against this project (a preview deploy, or `npm run dev` with `NEXT_PUBLIC_SUPABASE_*` pointed at
      it and the C# API on the same database):
  - [ ] Google sign-in lands on the home page; a non-whitelisted Google account is refused
  - [ ] Join today's room, start a round, roll, and see a second browser update live (broadcast)
  - [ ] Close the round; the recap shows; `/stats` and a player page (`/<playerId>`) load
  - [ ] Settings: change your usual drink and reload
  - [ ] Admin menu -> Whitelist (admin mode on): add an email, see it listed, remove it
  - [ ] Sign out and back in
  - [ ] Browser devtools Network tab: no requests to `/rest/v1`
```

For production (#667's second criterion), switch the Data API off the same way, run the app smoke test above against
production, and check the Supabase API logs for any `/rest/v1` traffic in the hour after.

## Whitelisting

Whitelisting no longer touches PostgREST (#679). An admin adds and removes emails on the admin page's **Whitelist**
screen (`/admin/whitelist`), which calls the C# API's admin-only `/admin/whitelist` endpoints. The old
`npm run whitelist:add` script, which POSTed to `/rest/v1/whitelist` with a privileged key, is gone. The
checklist above covers the screen.

Once the Data API is off in production, nothing in the repo needs a production secret key; the app runs on a publishable
key (`sb_publishable_...`) alone (#681). The smoke suite uses the test project's own publishable and secret keys
(`SUPABASE_TEST_PUBLISHABLE_KEY` and `SUPABASE_TEST_SECRET_KEY`) for Auth sign-in, realtime broadcast, and the Auth Admin
API only.
