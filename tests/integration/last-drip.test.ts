import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  createTestAdminClient,
  createTestCleanup,
  hasAnonTestEnv,
} from "./setup";

// Runs against a real Supabase stack. Issue #426 (spec #401, design #380):
// Last Drip -- "Force the winner of the previous round to make tea instead.
// They gain no modifier from this tea-making." A tea_maker_override with mode
// `prev_round_highest` and modifier_gain 0 at tier 2 of the ladder: the
// previous resolved round's highest layer-0 roller in the room brews (ties:
// lowest modifier_snapshot, then lowest player id). Issue #470: a previous
// winner who isn't a Participant this round, or is Roll-Exempt, is passed
// over for the next-highest previous-round roller. Inert, with a no-op Trace
// step and a reason, only when there's no previous resolved round or nobody
// in its roll list qualifies.
describe.skipIf(!hasAnonTestEnv)("Last Drip: previous round's highest roller brews (#426)", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());

  it("is un-benched: the card is in the deck and carries a prev_round_highest override with no gain", async () => {
    const { data: card, error } = await admin
      .from("spell_cards")
      .select("id, spell_deck_instances(location), spell_card_effects(target_role, effect_kind, effect_params)")
      .eq("name", "Last Drip")
      .single();
    expect(error).toBeNull();
    const c = card as unknown as {
      spell_deck_instances: { location: string }[];
      spell_card_effects: { target_role: string; effect_kind: string; effect_params: Record<string, unknown> }[];
    };
    expect(c.spell_deck_instances.map((i) => i.location)).not.toContain("benched");
    expect(c.spell_card_effects).toEqual([
      {
        target_role: "TABLE",
        effect_kind: "tea_maker_override",
        effect_params: { mode: "prev_round_highest", modifier_gain: 0 },
      },
    ]);
  });

  // Issue #470: the cast-time notice reads _last_drip_target for the open round.
});
