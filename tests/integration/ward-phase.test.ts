import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  createTestAdminClient,
  createTestCleanup,
  hasAnonTestEnv,
} from "./setup";

// Runs against a real Supabase stack. The ward cards' catalog rows (#309, spec
// §7). Recording a ward and an earlier ward blocking a later overlapping one
// (record_active_effect_if_persistent, _rr_ward_wards_ward) are C# since #672:
// ActiveEffectPersistence, pinned by WriteBridgePortTests.

describe.skipIf(!hasAnonTestEnv)("ward phase (#309): polarity x domain immunity filter", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());

  it("the four ward cards map to their spec §7 effect_params", async () => {
    const { data: rows, error } = await admin
      .from("spell_card_effects")
      .select("effect_kind, effect_params, spell_cards!inner(name, duration_rounds)")
      .in("spell_cards.name", ["Jinxed Biscuit", "Cast-Iron Kettle", "Bag for Life", "Eternal Steep"]);
    expect(error).toBeNull();

    const byName = Object.fromEntries(
      (rows ?? []).map((r) => {
        const card = r.spell_cards as unknown as { name: string; duration_rounds: number | null };
        return [card.name, { ...r, duration_rounds: card.duration_rounds }];
      }),
    );

    expect(byName["Jinxed Biscuit"]).toMatchObject({
      effect_kind: "ward",
      effect_params: { polarity: ["positive"], domain: ["modifier", "roll"] },
      duration_rounds: 3,
    });
    expect(byName["Cast-Iron Kettle"]).toMatchObject({
      effect_kind: "ward",
      effect_params: { polarity: ["negative"], domain: ["modifier", "roll"] },
      duration_rounds: 5,
    });
    expect(byName["Bag for Life"]).toMatchObject({
      effect_kind: "ward",
      effect_params: { polarity: ["positive", "negative"], domain: ["modifier"], block_copy: true },
      duration_rounds: null,
    });
    expect(byName["Eternal Steep"]).toMatchObject({
      effect_kind: "ward",
      effect_params: {
        polarity: ["positive", "negative"],
        domain: ["modifier"],
        block_earned_modifier: true,
      },
      duration_rounds: null,
    });
  });
});
