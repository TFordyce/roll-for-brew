import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  createTestAdminClient,
  createTestCleanup,
  hasAnonTestEnv,
} from "./setup";

// Runs against a real Supabase stack. Covers issue #321 -- Tier A primitive 5,
// the "targeting skip" flag (migration 0099). Cloud of Cream drops its holder
// from highest/lowest-modifier *target selection* in resolve_round Phase 4c
// (lowest_gains_highest_modifier -- both the highest-modifier source and the
// lowest beneficiary set) and Phase 5 (tea_maker_override mode
// `highest_modifier`); the next eligible player is used. The flag never
// changes the holder's own composed modifier or the default brewer pick.
// What is left here is the catalog row. Recording the active effect is C#
// since #672 (ActiveEffectPersistence.Record).

describe.skipIf(!hasAnonTestEnv)("targeting skip -- Cloud of Cream (#321)", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());

  it("the Cloud of Cream catalog row maps to one CASTER targeting_skip effect with duration 2", async () => {
    const { data: card } = await admin
      .from("spell_cards")
      .select("id, duration_rounds")
      .eq("name", "Cloud of Cream")
      .single();
    expect(card!.duration_rounds).toBe(2);

    const { data: effects } = await admin
      .from("spell_card_effects")
      .select("target_role, effect_kind, effect_params")
      .eq("card_id", card!.id);
    expect(effects).toEqual([
      { target_role: "CASTER", effect_kind: "targeting_skip", effect_params: {} },
    ]);
  });
});
