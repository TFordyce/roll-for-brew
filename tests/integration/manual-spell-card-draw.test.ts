import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  createTestAdminClient,
  createTestCleanup,
  hasAnonTestEnv,
  recordPendingDrawAs,
  signUpSignInAndEnterRoom,
  startRoundAs,
} from "./setup";

// Runs against a real, dedicated test Supabase project. get_pending_spell_draw
// (0036) reads back the caller's Pending Spell Draw for a round. Recording and
// drawing it are the C# API's now (#553/#554, SpellDrawHttpTests).
describe.skipIf(!hasAnonTestEnv)("get_pending_spell_draw", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());

  it("reads back a recorded pending draw", async () => {
    const { client } = await signUpSignInAndEnterRoom(admin, cleanup, "pending-roundtrip");
    const { data: roundId, error: roundError } = await startRoundAs(client);
    if (roundError) throw roundError;
    cleanup.trackRound(roundId);

    const { error: recordError } = await recordPendingDrawAs(client, roundId, "nat20");
    expect(recordError).toBeNull();

    const { data, error } = await client.rpc("get_pending_spell_draw", { p_round_id: roundId });
    expect(error).toBeNull();
    expect(data).toEqual([{ trigger: "nat20" }]);
  });
});
