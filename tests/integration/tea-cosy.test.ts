import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  createTestAdminClient,
  createTestCleanup,
  hasAnonTestEnv,
} from "./setup";

// Runs against a real Supabase stack. Issue #434 (spec #401): Tea Cosy --
// "You are exempt from rolling this round. You cannot be the tea-maker."
//
//   * One catalog effect row, CASTER / brewer_immunity {mode: 'tea_cosy',
//     exempt_from_rolling: true}, on a card whose duration_rounds is 1. The
//     cast promotes a one-round, dispellable brewer_immunity row (Brewer
//     Immunity, #428) and carries the Roll Exemption flag (#433).
//   * Countered: both halves go -- the source cast is negated, so the
//     immunity isn't live, and the caster rolls late once the window closes.
//   * A Round replay's clean slate deletes the cast: no exemption, no
//     immunity.
//   * Every participant on Tea Cosy: no layer-0 roll is expected, the round
//     resolves at close, and immunity gives way to a Tie-Break Reroll.
// What is left here is the catalog row. Promoting the immunity row is C#
// since #672 (ActiveEffectPersistence.Record).

const COSY = "Tea Cosy";

describe.skipIf(!hasAnonTestEnv)("Tea Cosy (#434)", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());

  // -----------------------------------------------------------------------
  // The card.
  // -----------------------------------------------------------------------

  it("is un-benched, with one CASTER brewer_immunity row (tea_cosy, exempt from rolling) lasting one round", async () => {
    const { data: inst } = await admin
      .from("spell_deck_instances")
      .select("location, spell_cards!inner(name)")
      .eq("spell_cards.name", COSY)
      .single();
    expect(inst!.location).not.toBe("benched");

    const { data: card } = await admin.from("spell_cards").select("duration_rounds").eq("name", COSY).single();
    expect(card!.duration_rounds).toBe(1);

    const { data: effects } = await admin
      .from("spell_card_effects")
      .select("target_role, effect_kind, effect_params, spell_cards!inner(name)")
      .eq("spell_cards.name", COSY);
    expect(effects).toHaveLength(1);
    expect(effects![0]).toMatchObject({
      target_role: "CASTER",
      effect_kind: "brewer_immunity",
      effect_params: { mode: "tea_cosy", exempt_from_rolling: true },
    });
  });
});
