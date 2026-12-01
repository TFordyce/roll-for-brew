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
} from "./setup";

// Runs against a real, dedicated test Supabase project. Exercises issue
// #115's TABLE/ALL_OTHER_PLAYERS/CHOSEN_PLAYERS/WILD target-role resolution
// (supabase/migrations/0033_spell_cards_table_wild_casting.sql) — the roles
// 0032 reserved but cast_spell_card/cast_reaction_spell_card rejected
// outright until now.
describe.skipIf(!hasAnonTestEnv)("spell cards: TABLE/WILD casting (#115)", () => {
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

  it("Boil Over (TABLE/set_modifier) fans out to every participant once declare-in closes", async () => {
    const [caster, target] = await Promise.all([
      signUp("boil-over-caster"),
      signUp("boil-over-target"),
    ]);
    await forceHold(admin, caster.googleSub, "Boil Over");

    const { data: roundId } = await startRoundAs(caster.client);
    cleanup.trackRound(roundId as string);
    await declareInAs(target.client, roundId);

    const { data: castId, error: castError } = await castCardAs(caster.client, roundId);
    expect(castError).toBeNull();
    expect(castId).toBeTruthy();

    // Before close_round, the roster isn't final yet — the effect is
    // deferred (a placeholder row, not yet visible to roundModifierEffects).
    const { data: beforeCloseAll } = await roundModifierEffects(admin, caster.client, roundId);
    const beforeClose = byTarget(
      beforeCloseAll as { target_player_id: string }[],
      caster.googleSub,
      target.googleSub,
    );
    expect(beforeClose).toHaveLength(0);

    const { error: closeError } = await closeRoundAs(roundId);
    expect(closeError).toBeNull();

    const { data: effectsAll, error: effectsError } = await roundModifierEffects(admin, caster.client, roundId);
    expect(effectsError).toBeNull();

    const rows = byTarget(
      effectsAll as { target_player_id: string; effect_kind: string; effect_params: Record<string, unknown> }[],
      caster.googleSub,
      target.googleSub,
    );
    expect(rows).toHaveLength(2);
    expect(rows.map((r) => r.target_player_id).sort()).toEqual([caster.googleSub, target.googleSub].sort());
    for (const row of rows) {
      expect(row.effect_kind).toBe("set_modifier");
      expect(row.effect_params).toEqual({ value: 0 });
    }
  });

  it("Scalding Pour (ALL_OTHER_PLAYERS/flat_modifier) excludes the caster", async () => {
    const [caster, target] = await Promise.all([
      signUp("scalding-pour-caster"),
      signUp("scalding-pour-target"),
    ]);
    await forceHold(admin, caster.googleSub, "Scalding Pour");

    const { data: roundId } = await startRoundAs(caster.client);
    cleanup.trackRound(roundId as string);
    await declareInAs(target.client, roundId);

    await castCardAs(caster.client, roundId);
    await closeRoundAs(roundId);

    const { data: effects } = await roundModifierEffects(admin, caster.client, roundId);
    const rows = byTarget(
      effects as {
        target_player_id: string;
        effect_kind: string;
        effect_params: Record<string, unknown>;
        resolved_value: number | null;
        card_name: string;
        caster_player_id: string;
      }[],
      caster.googleSub,
      target.googleSub,
    );

    expect(rows).toHaveLength(1);
    expect(rows[0]).toEqual({
      target_player_id: target.googleSub,
      effect_kind: "flat_modifier",
      effect_params: { delta: -3 },
      resolved_value: null,
      card_name: "Scalding Pour",
      caster_player_id: caster.googleSub,
    });
  });
});
