import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  byTarget,
  createTestAdminClient,
  createTestCleanup,
  forceHold,
  hasAnonTestEnv,
  roundModifierEffects,
  signUpSignInAndEnterRoom,
  closeRoundAs,
  declareInAs,
  startRoundAs,
  castCardAs,
  setCastTargetAs,
} from "./setup";

// Runs against a real, dedicated test Supabase project. Exercises the
// spell-card catalog/deck (0017/0018, issue #66) and pre-roll casting
// (0019, issue #67) RPCs through real signed-in sessions.
describe.skipIf(!hasAnonTestEnv)("spell cards: catalog, draw/hold/swap, pre-roll casting", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());

  function signUpSignInAndEnter(label: string) {
    return signUpSignInAndEnterRoom(admin, cleanup, label);
  }

  it("seeds the catalog with all 71 cards across the documented tier split", async () => {
    const { count: total } = await admin
      .from("spell_cards")
      .select("*", { count: "exact", head: true });
    expect(total).toBe(71);

    const { count: common } = await admin
      .from("spell_cards")
      .select("*", { count: "exact", head: true })
      .eq("tier", "common");
    const { count: rare } = await admin
      .from("spell_cards")
      .select("*", { count: "exact", head: true })
      .eq("tier", "rare");
    const { count: epic } = await admin
      .from("spell_cards")
      .select("*", { count: "exact", head: true })
      .eq("tier", "epic");

    expect(common).toBe(22);
    expect(rare).toBe(35);
    expect(epic).toBe(14);
  });

  it("seeds exactly one deck instance per catalog card", async () => {
    const { count } = await admin
      .from("spell_deck_instances")
      .select("*", { count: "exact", head: true });
    expect(count).toBe(71);
  });

  it("an opponent-targeted card can be armed with no target while the round is still open, then targeted after close", async () => {
    const [{ client: casterClient, googleSub: casterSub }, { client: targetClient, googleSub: targetSub }] = await Promise.all([
      signUpSignInAndEnter("cast-opp-caster"),
      signUpSignInAndEnter("cast-opp-target"),
    ]);
    await forceHold(admin, casterSub, "Milky Brew");

    const { data: roundId } = await startRoundAs(casterClient);
    cleanup.trackRound(roundId as string);
    await declareInAs(targetClient, roundId);

    const { data: castId, error: castError } = await castCardAs(casterClient, roundId);
    expect(castError).toBeNull();

    const { data: pending } = await casterClient.rpc("get_my_pending_casts", {
      p_round_id: roundId,
    });
    expect(pending).toEqual([{ cast_id: castId, card_name: "Milky Brew", target: "OPPONENT" }]);

    await declareInAs(casterClient, roundId);
    const { error: closeError } = await closeRoundAs(roundId);
    expect(closeError).toBeNull();

    const { error: targetError } = await setCastTargetAs(castId, targetSub);
    expect(targetError).toBeNull();

    const { data: effects } = await roundModifierEffects(admin, casterClient, roundId);
    // Room-wide read (roundModifierEffects): filter to this test's own
    // target before asserting exact contents (issue #147).
    expect(byTarget(effects as { target_player_id: string }[], targetSub)).toEqual([
      {
        target_player_id: targetSub,
        effect_kind: "set_modifier",
        effect_params: { value: 0 },
        resolved_value: null,
        card_name: "Milky Brew",
        caster_player_id: casterSub,
      },
    ]);
  });
});
