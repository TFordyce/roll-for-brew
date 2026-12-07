import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  closeTestDb,
  createTestAdminClient,
  createTestCleanup,
  hasTestEnv,
  testDb,
  uniqueTestEmail,
  whitelistEmail,
} from "./setup";

// Verifies the on_auth_user_upsert_player trigger
// (supabase/migrations/0001_auth_whitelist_and_players.sql) populates and
// keeps public.players in sync with the Google identity, for a whitelisted
// user only.
describe.skipIf(!hasTestEnv)("players table upsert from Google identity", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());
  afterAll(() => closeTestDb());

  it("creates a players row keyed by Google sub on first login", async () => {
    const email = uniqueTestEmail("first-login");
    cleanup.trackWhitelistedEmail(email);
    await whitelistEmail(email);

    const googleSub = `google-sub-${Date.now()}`;
    const { data, error } = await admin.auth.admin.createUser({
      email,
      email_confirm: true,
      user_metadata: {
        sub: googleSub,
        name: "First Login Player",
        avatar_url: "https://example.com/first.png",
      },
    });
    expect(error).toBeNull();
    if (data.user) cleanup.trackUser(data.user.id);

    const { rows } = await testDb().query(
      "select id, email, display_name, avatar_url from public.players where id = $1",
      [googleSub],
    );

    expect(rows).toHaveLength(1);
    expect(rows[0]).toMatchObject({
      id: googleSub,
      email,
      display_name: "First Login Player",
      avatar_url: "https://example.com/first.png",
    });
  });

  it("upserts (not duplicates) the players row when the Google profile changes on a later login", async () => {
    const email = uniqueTestEmail("returning");
    cleanup.trackWhitelistedEmail(email);
    await whitelistEmail(email);

    const googleSub = `google-sub-returning-${Date.now()}`;
    const { data, error } = await admin.auth.admin.createUser({
      email,
      email_confirm: true,
      user_metadata: { sub: googleSub, name: "Old Name" },
    });
    expect(error).toBeNull();
    const userId = data.user!.id;
    cleanup.trackUser(userId);

    await admin.auth.admin.updateUserById(userId, {
      user_metadata: {
        sub: googleSub,
        name: "New Name",
        avatar_url: "https://example.com/new.png",
      },
    });

    const { rows: players } = await testDb().query(
      "select id, display_name, avatar_url from public.players where id = $1",
      [googleSub],
    );

    expect(players).toHaveLength(1);
    expect(players[0]).toMatchObject({
      id: googleSub,
      display_name: "New Name",
      avatar_url: "https://example.com/new.png",
    });
  });
});
