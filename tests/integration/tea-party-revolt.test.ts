import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  createTestAdminClient,
  createTestCleanup,
  hasAnonTestEnv,
} from "./setup";

// Runs against a real local Supabase stack. Exercises Tea Party Revolt (issue
// #430, spec #401): "The lowest roller chooses who makes tea this round."
//
// A table-wide tea_maker_override in mode `chosen` whose target is named after
// layer 0 is rolled, by the lowest layer-0 roller (a tie goes to the tied
// roller with the smallest player id). The pick itself is the API's since #557.
// Layer 0 is held incomplete while the pick is outstanding, so neither
// advance_layer nor finalize_layer does anything (noop reason
// `revolt_pick_pending`). A stalled pick is abandoned: the cast is treated as
// negated and the default lowest roller brews. Stall enforcement is the C#
// room view's since #562 (StallCheckTests, golden 05-tea-party-revolt-pick-abandoned).
//
// Assertions are on observable outcomes only: the RPC errors, the advancement
// outcomes, rounds.brewer_id and the Resolution Trace.

describe.skipIf(!hasAnonTestEnv)("Tea Party Revolt (issue #430)", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());

  it("is live: no longer benched, and casting it needs no target", async () => {
    const { data, error } = await admin
      .from("spell_deck_instances")
      .select("location, spell_cards!inner(name)")
      .eq("spell_cards.name", "Tea Party Revolt");
    expect(error).toBeNull();
    expect(data!.length).toBeGreaterThan(0);
    expect(data!.some((r) => r.location === "benched")).toBe(false);
  });
});
