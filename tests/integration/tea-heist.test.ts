import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  createTestAdminClient,
  createTestCleanup,
  forceHold,
  hasAnonTestEnv,
  signUpSignInAndEnterRoom,
  declareInAs,
  startRoundAs,
} from "./setup";

// Runs against a real local Supabase stack. Exercises Tea Heist (issue #438,
// spec #401): "Steal a card from another player's hand. They draw nothing in
// return."
//
// The cast pins the victim's held card; the card only moves when the round
// finalizes (finalize_layer's commit step, ADR 0005 #383 amendment as
// re-amended by #438), never at cast time and never when a viewer's
// Provisional Recap dry-runs the resolver. Countered: nothing moves. The
// victim playing the pinned card first (including as a counter): fizzles. A
// Time for Brew replay hands the card back.
//
// Assertions are on observable outcomes only: card locations / holders, the
// finalize_layer result and the Resolution Trace.

describe.skipIf(!hasAnonTestEnv)("Tea Heist (issue #438)", () => {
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

  type Player = Awaited<ReturnType<typeof signUp>>;

  async function startRound(starter: Player, others: Player[]) {
    const { data: roundId, error } = await startRoundAs(starter.client);
    expect(error).toBeNull();
    cleanup.trackRound(roundId as string);
    for (const o of others) {
      const { error: dErr } = await declareInAs(o.client, roundId);
      expect(dErr).toBeNull();
    }
    return roundId as string;
  }

  // ==========================================================================
  // Picker + cast validation
  // ==========================================================================

  it("get_heist_targets lists only other participants holding a card, and only for the Tea Heist holder", async () => {
    const [thief, holder, emptyHanded] = await Promise.all([
      signUp("heist-pick-thief"),
      signUp("heist-pick-holder"),
      signUp("heist-pick-empty"),
    ]);
    const roundId = await startRound(thief, [holder, emptyHanded]);
    await forceHold(admin, holder.googleSub, "Lucky Sip");

    // Not holding Tea Heist yet: nothing is listed.
    const { data: before, error: beforeErr } = await thief.client.rpc("get_heist_targets", { p_round_id: roundId });
    expect(beforeErr).toBeNull();
    expect(before).toEqual([]);

    await forceHold(admin, thief.googleSub, "Tea Heist");
    const { data, error } = await thief.client.rpc("get_heist_targets", { p_round_id: roundId });
    expect(error).toBeNull();
    expect(data).toEqual([holder.googleSub]);
  });

  // ==========================================================================
  // Resolution outcomes
  // ==========================================================================

  // ==========================================================================
  // Replay
  // ==========================================================================
});
