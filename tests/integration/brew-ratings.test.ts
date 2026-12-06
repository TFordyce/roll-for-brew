import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { createTestAdminClient, createTestCleanup, hasAnonTestEnv, signUpSignInIntoNonTestRoom } from "./setup";

// Runs against a real, dedicated test Supabase project. Exercises the
// brew_ratings table's RLS (supabase/migrations/0058_brew_ratings.sql, issue
// #209). Submit and withdraw are the C# API's since #662 (RatingsHttpTests);
// the SQL that used to do them is gone, so the rating is seeded directly.
describe.skipIf(!hasAnonTestEnv)("brew ratings: RLS", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());

  // Own room, not today's shared one: the Rating Window closes on *any* newer
  // resolved round in the room, so a round another file resolved in today's
  // room within the last hour would reject these backdated seeds (#422).
  function signUp(label: string) {
    return signUpSignInIntoNonTestRoom(admin, cleanup, label);
  }

  async function seedResolvedRound(options: {
    roomId: string;
    startedBy: string;
    brewerId: string;
    participantIds: string[];
    resolvedAt: Date;
  }) {
    const { data, error } = await admin
      .from("rounds")
      .insert({
        room_id: options.roomId,
        started_by: options.startedBy,
        status: "resolved",
        brewer_id: options.brewerId,
        cups_made: 1,
        resolved_at: options.resolvedAt.toISOString(),
      })
      .select("id")
      .single();
    if (error) throw error;

    const roundId = data.id as string;
    cleanup.trackRound(roundId);

    const { error: participantsError } = await admin
      .from("round_participants")
      .insert(options.participantIds.map((playerId) => ({ round_id: roundId, player_id: playerId })));
    if (participantsError) throw participantsError;

    return roundId;
  }

  it("RLS: a rater can read back their own row; a different player (including the brewer) cannot", async () => {
    const [brewer, rater, bystander] = await Promise.all([
      signUp("brewrate-rls-brewer"),
      signUp("brewrate-rls-rater"),
      signUp("brewrate-rls-bystander"),
    ]);

    const roundId = await seedResolvedRound({
      roomId: brewer.roomId,
      startedBy: brewer.googleSub,
      brewerId: brewer.googleSub,
      participantIds: [brewer.googleSub, rater.googleSub, bystander.googleSub],
      resolvedAt: new Date(),
    });

    // Seeded as the API writes it: submit_brew_rating went at #662 (migration 0184).
    const { data: seeded, error: seedError } = await admin
      .from("brew_ratings")
      .insert({ round_id: roundId, brewer_id: brewer.googleSub, rater_player_id: rater.googleSub, score: 4 })
      .select("id")
      .single();
    if (seedError) throw seedError;
    const ratingId = seeded.id as string;

    const { data: ownRow, error: ownError } = await rater.client
      .from("brew_ratings")
      .select("id, score")
      .eq("id", ratingId)
      .maybeSingle();
    expect(ownError).toBeNull();
    expect(ownRow?.score).toBe(4);

    const { data: brewerView } = await brewer.client
      .from("brew_ratings")
      .select("id")
      .eq("id", ratingId)
      .maybeSingle();
    expect(brewerView).toBeNull();

    const { data: bystanderView } = await bystander.client
      .from("brew_ratings")
      .select("id")
      .eq("id", ratingId)
      .maybeSingle();
    expect(bystanderView).toBeNull();
  });
});
