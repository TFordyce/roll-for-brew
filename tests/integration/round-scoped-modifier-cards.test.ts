import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  createTestAdminClient,
  createTestCleanup,
  hasAnonTestEnv,
} from "./setup";

// Runs against a real Supabase stack. Covers issue #343 — the three
// round-scoped modifier snapshot cards (migration 0087):
//
//   * Bes-Tea (Common, OPPONENT) — copy the target's effective modifier
//     onto the caster for this round only.
//   * Tea Leaf (Rare, OPPONENT) — target's modifier drops to 0 this round;
//     the stolen amount is added to the caster's roll.
//   * Spillage (Rare, OPPONENT) — floor(m/2) leaves the target this round
//     and joins the caster's roll.
//
// What each cast emits is the API's since #557 (SpellCastingTests); only the
// deck check is left here.

describe.skipIf(!hasAnonTestEnv)("Round-scoped modifier snapshot cards (issue #343)", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());

  // ---------------------------------------------------------------------
  // Un-benched: all three are back in the draw pool (migration 0087).
  // ---------------------------------------------------------------------
  for (const name of ["Bes-Tea", "Tea Leaf", "Spillage"]) {
    it(`${name}'s deck instance is drawable (location = 'in_deck', unheld)`, async () => {
      const { data: card } = await admin
        .from("spell_cards")
        .select("id")
        .eq("name", name)
        .single();

      const { data: instance } = await admin
        .from("spell_deck_instances")
        .select("location, held_by_player")
        .eq("card_id", card!.id)
        .single();
      expect(instance).toEqual({ location: "in_deck", held_by_player: null });
    });
  }

  // ---------------------------------------------------------------------
  // Bes-Tea
  // ---------------------------------------------------------------------

  // ---------------------------------------------------------------------
  // Guard: these cards need a concrete target at cast time.
  // ---------------------------------------------------------------------
});
