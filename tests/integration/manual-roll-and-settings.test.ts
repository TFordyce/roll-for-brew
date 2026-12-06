import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  createTestAdminClient,
  createTestCleanup,
  hasAnonTestEnv,
  signUpSignInAndEnterRoom,
} from "./setup";

// Runs against a real, dedicated test Supabase project. Exercises the
// player_settings table (supabase/migrations/
// 0008_player_settings_and_manual_rolls.sql) and the rolls read policy
// through real signed-in sessions (issue #22). Submitting a manual roll is
// the API's RollSubmission now (#552).
describe.skipIf(!hasAnonTestEnv)("manual roll entry + player_settings (issue #22)", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());

  function signUp(label: string) {
    return signUpSignInAndEnterRoom(admin, cleanup, label);
  }

  it("rejects an out-of-range roll_input_mode value", async () => {
    const player = await signUp("settings-invalid");

    // The check constraint, written as the service role (#665 dropped the own-row RLS policies).
    const { error } = await admin
      .from("player_settings")
      .upsert({ player_id: player.googleSub, roll_input_mode: "bogus" });
    expect(error).not.toBeNull();
  });
});
