import { createClient, type SupabaseClient } from "@supabase/supabase-js";

// The thin end-to-end smoke set (#666). Since the C# port (spec #533) the browser uses only `supabase.auth` and
// realtime broadcast, and `public` is closed to `anon` and `authenticated` (ADR 0013). Rules, reads and the SQL
// views are tested in C# (`api/tests`). What is left here is what only a real Supabase stack can show: the Auth hooks
// on GoTrue's real sign-in path, the players upsert trigger, PostgREST refusing a signed-in player, and broadcast.
// The service-role client below only seeds and cleans up the whitelist and players.

export const TEST_URL = process.env.SUPABASE_TEST_URL;
export const TEST_ANON_KEY = process.env.SUPABASE_TEST_ANON_KEY;
export const TEST_SERVICE_ROLE_KEY = process.env.SUPABASE_TEST_SERVICE_ROLE_KEY;

export const hasTestEnv = Boolean(TEST_URL && TEST_SERVICE_ROLE_KEY);
export const hasAnonTestEnv = Boolean(hasTestEnv && TEST_ANON_KEY);

/**
 * Service-role client against the test stack. It seeds the server-side-only whitelist table and drives the Admin API
 * the way the real GoTrue auth flow does.
 */
export function createTestAdminClient(): SupabaseClient {
  if (!hasTestEnv) {
    throw new Error(
      "SUPABASE_TEST_URL / SUPABASE_TEST_SERVICE_ROLE_KEY are not set — " +
        "integration tests should have been skipped via hasTestEnv.",
    );
  }

  return createClient(TEST_URL!, TEST_SERVICE_ROLE_KEY!, {
    auth: { autoRefreshToken: false, persistSession: false },
  });
}

/**
 * Anon-key client against the test stack: what the browser holds. Signing in through it is the only way to drive
 * GoTrue's real token-issuance path, and so the Custom Access Token hook, the way a real login does.
 */
export function createTestAnonClient(): SupabaseClient {
  if (!hasAnonTestEnv) {
    throw new Error(
      "SUPABASE_TEST_ANON_KEY is not set — integration tests should have " +
        "been skipped via hasAnonTestEnv.",
    );
  }

  return createClient(TEST_URL!, TEST_ANON_KEY!, {
    auth: { autoRefreshToken: false, persistSession: false },
  });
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

  const { error: whitelistError } = await admin.from("whitelist").insert({ email: email.toLowerCase() });
  if (whitelistError) throw whitelistError;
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
    const { error } = await admin.from("players").delete().in("id", sub ? [sub, userId] : [userId]);
    if (error) throw error;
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
      if (emails.length > 0) await admin.from("whitelist").delete().in("email", emails);
    },
  };
}
