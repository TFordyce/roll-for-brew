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
  declareInAs,
  startRoundAs,
  castCardAs,
} from "./setup";

// Runs against a real, dedicated test Supabase project. Exercises
// spell_active_effects and its RPCs (supabase/migrations/
// 0020_spell_active_effects.sql, issue #69): a persistent modifier-bucket
// effect (Caffeine Crash) composing across its remaining rounds and
// expiring on schedule, and a Detox-style card (Lesser Detox) ending
// another player's active effect early, scoped by tier. The Detox tests went
// at #557 (the dispel is the API's).

describe.skipIf(!hasAnonTestEnv)("spell active effects: persistence, expiry, and Detox", () => {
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

  it("negating the originating cast re-projects a persistent effect away (#310)", async () => {
    const [caster, target] = await Promise.all([signUp("negate-caster"), signUp("negate-target")]);
    await forceHold(admin, caster.googleSub, "Caffeine Crash");

    const { data: roundId } = await startRoundAs(caster.client);
    cleanup.trackRound(roundId as string);
    await declareInAs(target.client, roundId);
    const { data: castId, error: castError } = await castCardAs(caster.client, roundId, { targetPlayerId: target.googleSub });
    expect(castError).toBeNull();

    // Present while the source cast stands.
    const { data: before } = await roundModifierEffects(admin, caster.client, roundId);
    expect(byTarget(before as { target_player_id: string }[], target.googleSub)).toHaveLength(1);

    // Negate the source cast — the projection re-derives without it.
    const { error: negErr } = await admin
      .from("spell_casts")
      .update({ negated: true })
      .eq("id", castId);
    expect(negErr).toBeNull();

    const { data: after } = await roundModifierEffects(admin, caster.client, roundId);
    expect(byTarget(after as { target_player_id: string }[], target.googleSub)).toEqual([]);
  });
});
