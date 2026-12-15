import { createClient, type SupabaseClient } from "@supabase/supabase-js";
import pg from "pg";

// The thin end-to-end smoke set (#666). Since the C# port (spec #533) the browser uses only `supabase.auth` and
// realtime broadcast, and `public` is closed to `anon` and `authenticated` (ADR 0013). Rules, reads and the SQL
// views are tested in C# (`api/tests`). What is left here is what only a real Supabase stack can show: the Auth hooks
// on GoTrue's real sign-in path, the players upsert trigger, PostgREST refusing a signed-in player, and broadcast.
// Seeds and cleanup go straight to Postgres (`TEST_DATABASE_URL`), never through PostgREST, so the suite also runs
// against a project with the Data API switched off (#667). The secret key only drives the Auth Admin API.

export const TEST_URL = process.env.SUPABASE_TEST_URL?.trim();
export const TEST_PUBLISHABLE_KEY =
  process.env.SUPABASE_TEST_PUBLISHABLE_KEY?.trim() || process.env.SUPABASE_TEST_ANON_KEY?.trim();
export const TEST_SECRET_KEY =
  process.env.SUPABASE_TEST_SECRET_KEY?.trim() || process.env.SUPABASE_TEST_SERVICE_ROLE_KEY?.trim();
export const TEST_DATABASE_URL = process.env.TEST_DATABASE_URL?.trim();

export const hasTestEnv = Boolean(TEST_URL && TEST_SECRET_KEY && TEST_DATABASE_URL);
export const hasAnonTestEnv = Boolean(hasTestEnv && TEST_PUBLISHABLE_KEY);

/**
 * Secret-key admin client against the test stack. It drives the Auth Admin API the way the real GoTrue auth flow does.
 * It never calls PostgREST: seed and read rows through `testDb` instead.
 */
export function createTestAdminClient(): SupabaseClient {
  if (!hasTestEnv) {
    throw new Error(
      "SUPABASE_TEST_URL / SUPABASE_TEST_SECRET_KEY / TEST_DATABASE_URL are not set — " +
        "integration tests should have been skipped via hasTestEnv.",
    );
  }

  return createClient(TEST_URL!, TEST_SECRET_KEY!, {
    auth: { autoRefreshToken: false, persistSession: false },
  });
}

/**
 * Publishable-key client against the test stack: what the browser holds. Signing in through it is the only way to drive
 * GoTrue's real token-issuance path, and so the Custom Access Token hook, the way a real login does.
 */
export function createTestAnonClient(): SupabaseClient {
  if (!hasAnonTestEnv) {
    throw new Error(
      "SUPABASE_TEST_PUBLISHABLE_KEY is not set — integration tests should have " +
        "been skipped via hasAnonTestEnv.",
    );
  }

  return createClient(TEST_URL!, TEST_PUBLISHABLE_KEY!, {
    auth: { autoRefreshToken: false, persistSession: false },
  });
}

let pool: pg.Pool | undefined;

/**
 * A direct Postgres connection to the test stack (`TEST_DATABASE_URL`, as `postgres`). It seeds the whitelist and reads
 * and cleans up players without PostgREST, so it works with the Data API off.
 */
export function testDb(): pg.Pool {
  if (!TEST_DATABASE_URL) {
    throw new Error("TEST_DATABASE_URL is not set — integration tests should have been skipped via hasTestEnv.");
  }
  pool ??= new pg.Pool({ connectionString: TEST_DATABASE_URL, max: 4, allowExitOnIdle: true });
  return pool;
}

export async function closeTestDb() {
  await pool?.end();
  pool = undefined;
}

export async function whitelistEmail(email: string) {
  await testDb().query("insert into public.whitelist (email) values ($1)", [email.toLowerCase()]);
}

export async function unwhitelistEmails(emails: string[]) {
  await testDb().query("delete from public.whitelist where email = any($1::text[])", [emails.map((e) => e.toLowerCase())]);
}

export function uniqueTestEmail(label: string) {
  return `roll-for-brew-test-${label}-${Date.now()}-${Math.random()
    .toString(36)
    .slice(2)}@example.com`;
}

/**
 * Whitelists and creates a user, then signs them in through the anon client. The sign-in is passwordless: the
 * session is minted from an admin-generated magiclink, and `verifyOtp` still runs GoTrue's real token-issuance path
 * (and so the Custom Access Token hook). `whitelist-gate.test.ts` keeps a password sign-in for the revocation check.
 */
export async function signUpAndSignIn(
  admin: SupabaseClient,
  cleanup: ReturnType<typeof createTestCleanup>,
  label: string,
) {
  const email = uniqueTestEmail(label);
  const googleSub = `google-sub-${label}-${Date.now()}-${Math.random().toString(36).slice(2)}`;
  cleanup.trackWhitelistedEmail(email);

  await whitelistEmail(email);
  const { data, error } = await admin.auth.admin.createUser({
    email,
    email_confirm: true,
    user_metadata: { sub: googleSub, name: `Player ${label}` },
  });
  if (error) throw error;
  cleanup.trackUser(data.user!.id);

  const client = createTestAnonClient();
  const { data: link, error: linkError } = await admin.auth.admin.generateLink({ type: "magiclink", email });
  if (linkError) throw linkError;
  const { error: signInError } = await client.auth.verifyOtp({
    type: "magiclink",
    token_hash: link.properties.hashed_token,
  });
  if (signInError) throw signInError;

  return { client, googleSub };
}

/**
 * Tracks the users and whitelist rows a test creates so one afterEach tears them down. A user's `players` row (keyed
 * by the Google sub in its metadata, else its auth id) goes before the auth user.
 */
export function createTestCleanup(admin: SupabaseClient) {
  const userIds: string[] = [];
  const whitelistedEmails: string[] = [];

  async function deleteUser(userId: string) {
    const { data } = await admin.auth.admin.getUserById(userId);
    const sub = data.user?.user_metadata?.sub as string | undefined;
    await testDb().query("delete from public.players where id = any($1::text[])", [sub ? [sub, userId] : [userId]]);
    await admin.auth.admin.deleteUser(userId);
  }

  return {
    trackUser(userId: string) {
      userIds.push(userId);
    },
    trackWhitelistedEmail(email: string) {
      whitelistedEmails.push(email.toLowerCase());
    },
    async run() {
      await Promise.all(userIds.splice(0).map(deleteUser));
      const emails = whitelistedEmails.splice(0);
      if (emails.length > 0) await unwhitelistEmails(emails);
    },
  };
}
