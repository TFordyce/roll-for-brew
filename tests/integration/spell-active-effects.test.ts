import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  byTarget,
  createTestAdminClient,
  createTestCleanup,
  forceHold,
  hasAnonTestEnv,
  roundModifierEffects,
  seedActiveEffect,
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

  /**
   * Seeds a Common-tier, positive-polarity persistent active effect. #312
   * retired `hidden_modifier` and deleted Cloud of Cream's effect row (its
   * surviving mechanic — targeting skip — is Tier A primitive 5, a later
   * ticket), so no castable Common-tier persistent card remains. The tests
   * below only exercise the spell_active_effects reader / dispel RPCs, not a
   * card's cast->record path (covered by the Caffeine Crash test above), so
   * seedActiveEffect stands the row up directly — card_id still points at
   * Cloud of Cream for a stable card_name / tier / polarity, and the source
   * cast it now requires (#310) lands in its own prior resolved round.
   */
  async function seedCommonActiveEffect(roomId: string, playerId: string) {
    const { effectId } = await seedActiveEffect(admin, cleanup, {
      roomId,
      targetPlayerId: playerId,
      casterId: playerId,
      cardName: "Cloud of Cream",
      effectKind: "flat_modifier",
      effectParams: {},
      roundsRemaining: 2,
    });
    return effectId;
  }

  it("roster badges (get_room_active_effects) show a positive-polarity badge for the caster's own Cloud of Cream", async () => {
    const caster = await signUp("cloud-caster");
    await seedCommonActiveEffect(caster.roomId, caster.googleSub);

    const { data: badges, error: badgesError } = await caster.client.rpc("get_room_active_effects", {
      p_room_id: caster.roomId,
    });
    expect(badgesError).toBeNull();
    // Room-wide RPC (get_room_active_effects): filter to this test's own
    // target before asserting exact contents (issue #147).
    expect(byTarget(badges as { target_player_id: string }[], caster.googleSub)).toEqual([
      {
        effect_id: expect.any(String),
        target_player_id: caster.googleSub,
        card_name: "Cloud of Cream",
        tier: "common",
        polarity: "positive",
        rounds_remaining: 2,
      },
    ]);
  });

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

  it("rebuild_active_effects_projection reproduces the incremental projection (#310)", async () => {
    const p1 = await signUp("rebuild-p1");

    // A dedicated room: rebuild_active_effects_projection rewrites a whole
    // room's projection, so it must not run against the shared suite room.
    const { data: room, error: roomErr } = await admin
      .from("rooms")
      .insert({ date: null })
      .select("id")
      .single();
    expect(roomErr).toBeNull();
    cleanup.trackRoom(room!.id);
    const { error: rpErr } = await admin
      .from("room_players")
      .insert({ room_id: room!.id, player_id: p1.googleSub });
    expect(rpErr).toBeNull();

    await seedActiveEffect(admin, cleanup, {
      roomId: room!.id,
      targetPlayerId: p1.googleSub,
      casterId: p1.googleSub,
      cardName: "Caffeine Crash",
      effectKind: "set_modifier",
      effectParams: { value: -1 },
      roundsRemaining: 2,
    });
    await seedActiveEffect(admin, cleanup, {
      roomId: room!.id,
      targetPlayerId: p1.googleSub,
      casterId: p1.googleSub,
      cardName: "Jinxed Biscuit",
      effectKind: "ward",
      effectParams: { polarity: ["positive"], domain: ["modifier"] },
      roundsRemaining: 3,
    });

    const cols =
      "target_player_id, caster_id, card_id, effect_kind, effect_params, rounds_remaining, source_cast_id";
    const snapshot = async () =>
      (
        await admin
          .from("spell_active_effects")
          .select(cols)
          .eq("room_id", room!.id)
          .order("source_cast_id")
      ).data;

    const incremental = await snapshot();
    expect(incremental).toHaveLength(2);

    const { error: rebuildErr } = await admin.rpc("rebuild_active_effects_projection", {
      p_room_id: room!.id,
    });
    expect(rebuildErr).toBeNull();

    expect(await snapshot()).toEqual(incremental);
  });
});
