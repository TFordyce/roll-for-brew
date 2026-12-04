import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  createTestAdminClient,
  createTestCleanup,
  hasAnonTestEnv,
  signUpSignInIntoNonTestRoom,
} from "./setup";

// Runs against a real, dedicated test Supabase project. Exercises the
// spell_card_ratings table's RLS (supabase/migrations/0073_spell_card_ratings.sql,
// issue #300) and get_player_spell_collection's my_rating / is_cast_eligible
// columns. Rating and withdrawing are the C# API's since #662
// (RatingsHttpTests); the SQL that used to do them is gone, so ratings are
// seeded directly.
//
// Seeds rounds and casts directly via the admin client (bypassing RLS and
// the full roll/resolve/cast RPC flow), the same approach brew-ratings.test.ts
// uses — eligibility here hinges only on a cast row's negated flag, its
// round's status, and its room's is_test flag.
describe.skipIf(!hasAnonTestEnv)("spell card ratings: RLS and the collection", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;
  let cardA: { instanceId: string; cardId: string };
  let cardB: { instanceId: string; cardId: string };

  beforeAll(async () => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);

    // Two in-deck instances of two distinct catalog cards — a cast just
    // needs a card_instance_id to chain sdi -> spell_cards; its location is
    // never touched here.
    const { data: instances, error } = await admin
      .from("spell_deck_instances")
      .select("id, card_id")
      .limit(500);
    if (error) throw error;
    const byCard = new Map<string, string>();
    for (const row of instances as { id: string; card_id: string }[]) {
      if (!byCard.has(row.card_id)) byCard.set(row.card_id, row.id);
    }
    const distinct = [...byCard.entries()];
    expect(distinct.length).toBeGreaterThanOrEqual(2);
    cardA = { cardId: distinct[0]![0], instanceId: distinct[0]![1] };
    cardB = { cardId: distinct[1]![0], instanceId: distinct[1]![1] };
  });

  afterEach(() => cleanup.run());

  // Cast eligibility requires the qualifying cast's round to be in a non-test
  // room; seed into an own room so another file flipping today's shared room
  // to is_test can't turn it off.
  function signUp(label: string) {
    return signUpSignInIntoNonTestRoom(admin, cleanup, label);
  }

  async function seedRound(options: {
    roomId: string;
    startedBy: string;
    status: "open" | "resolved";
    participantIds: string[];
  }): Promise<string> {
    const { data, error } = await admin
      .from("rounds")
      .insert({
        room_id: options.roomId,
        started_by: options.startedBy,
        status: options.status,
        brewer_id: options.status === "resolved" ? options.startedBy : null,
        cups_made: options.status === "resolved" ? 1 : null,
        resolved_at: options.status === "resolved" ? new Date().toISOString() : null,
      })
      .select("id")
      .single();
    if (error) throw error;
    const roundId = data.id as string;
    cleanup.trackRound(roundId);

    const { error: partError } = await admin
      .from("round_participants")
      .insert(options.participantIds.map((playerId) => ({ round_id: roundId, player_id: playerId })));
    if (partError) throw partError;

    return roundId;
  }

  async function seedCast(options: {
    roundId: string;
    casterId: string;
    instanceId: string;
    negated?: boolean;
  }): Promise<string> {
    const { data, error } = await admin
      .from("spell_casts")
      .insert({
        round_id: options.roundId,
        caster_id: options.casterId,
        card_instance_id: options.instanceId,
        negated: options.negated ?? false,
      })
      .select("id")
      .single();
    if (error) throw error;
    return data.id as string;
  }

  // Seeded as the API writes it: rate_spell_card went at #662 (migration 0184).
  async function seedRating(raterId: string, cardId: string, score: number): Promise<string> {
    const { data, error } = await admin
      .from("spell_card_ratings")
      .insert({ card_id: cardId, rater_player_id: raterId, score })
      .select("id")
      .single();
    if (error) throw error;
    return data.id as string;
  }

  it("get_player_spell_collection returns my_rating and is_cast_eligible per card", async () => {
    const rater = await signUp("spellrate-collection");
    const roundId = await seedRound({
      roomId: rater.roomId,
      startedBy: rater.googleSub,
      status: "resolved",
      participantIds: [rater.googleSub],
    });
    await seedCast({ roundId, casterId: rater.googleSub, instanceId: cardA.instanceId });
    await seedRating(rater.googleSub, cardA.cardId, 5);

    const { data, error } = await rater.client.rpc("get_player_spell_collection", {
      p_player_id: rater.googleSub,
    });
    expect(error).toBeNull();

    const rows = data as { card_id: string; my_rating: number | null; is_cast_eligible: boolean }[];
    const rated = rows.find((r) => r.card_id === cardA.cardId)!;
    expect(rated.my_rating).toBe(5);
    expect(rated.is_cast_eligible).toBe(true);

    const other = rows.find((r) => r.card_id === cardB.cardId)!;
    expect(other.my_rating).toBeNull();
    expect(other.is_cast_eligible).toBe(false);
  });

  it("get_player_spell_collection never exposes another player's rating or cast-eligibility", async () => {
    const [owner, viewer] = await Promise.all([
      signUp("spellrate-cross-owner"),
      signUp("spellrate-cross-viewer"),
    ]);
    const roundId = await seedRound({
      roomId: owner.roomId,
      startedBy: owner.googleSub,
      status: "resolved",
      participantIds: [owner.googleSub],
    });
    await seedCast({ roundId, casterId: owner.googleSub, instanceId: cardA.instanceId });
    await seedRating(owner.googleSub, cardA.cardId, 5);

    // The viewer loads the owner's collection — my_rating / is_cast_eligible
    // are scoped to the caller server-side, so the owner's score and cast
    // history must not appear in the payload at all.
    const { data, error } = await viewer.client.rpc("get_player_spell_collection", {
      p_player_id: owner.googleSub,
    });
    expect(error).toBeNull();

    const rows = data as { card_id: string; my_rating: number | null; is_cast_eligible: boolean }[];
    const rated = rows.find((r) => r.card_id === cardA.cardId)!;
    expect(rated.my_rating).toBeNull();
    expect(rated.is_cast_eligible).toBe(false);
  });

  it("a rating survives deletion of the round its qualifying cast belonged to; eligibility flips off", async () => {
    const rater = await signUp("spellrate-round-deleted");
    const roundId = await seedRound({
      roomId: rater.roomId,
      startedBy: rater.googleSub,
      status: "resolved",
      participantIds: [rater.googleSub],
    });
    await seedCast({ roundId, casterId: rater.googleSub, instanceId: cardA.instanceId });
    const ratingId = await seedRating(rater.googleSub, cardA.cardId, 4);

    // Deleting the round cascades its spell_casts away (0019) — the rating
    // row must persist regardless.
    await admin.from("rounds").delete().eq("id", roundId);

    const { data: stillThere } = await admin
      .from("spell_card_ratings")
      .select("score")
      .eq("id", ratingId)
      .single();
    expect(stillThere?.score).toBe(4);

    const { data } = await rater.client.rpc("get_player_spell_collection", {
      p_player_id: rater.googleSub,
    });
    const rows = data as { card_id: string; my_rating: number | null; is_cast_eligible: boolean }[];
    const rated = rows.find((r) => r.card_id === cardA.cardId)!;
    expect(rated.my_rating).toBe(4);
    expect(rated.is_cast_eligible).toBe(false);
  });

  it("RLS: a rater reads back their own row; a different player cannot", async () => {
    const [rater, bystander] = await Promise.all([
      signUp("spellrate-rls-rater"),
      signUp("spellrate-rls-bystander"),
    ]);
    const roundId = await seedRound({
      roomId: rater.roomId,
      startedBy: rater.googleSub,
      status: "resolved",
      participantIds: [rater.googleSub],
    });
    await seedCast({ roundId, casterId: rater.googleSub, instanceId: cardA.instanceId });

    const ratingId = await seedRating(rater.googleSub, cardA.cardId, 4);

    const { data: ownRow, error: ownError } = await rater.client
      .from("spell_card_ratings")
      .select("id, score")
      .eq("id", ratingId)
      .maybeSingle();
    expect(ownError).toBeNull();
    expect(ownRow?.score).toBe(4);

    const { data: bystanderView } = await bystander.client
      .from("spell_card_ratings")
      .select("id")
      .eq("id", ratingId)
      .maybeSingle();
    expect(bystanderView).toBeNull();
  });
});
