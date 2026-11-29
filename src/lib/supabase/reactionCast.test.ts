import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import type { ApiClient } from "../api/client";
import { castReactionSpellCard } from "./reactionWindow";
import { resolveCardSwap } from "./spellCards";

type Row = { room_id: string | null; enabled: boolean };

/** Flag rows for any slice, a round that sits in `roundRoom`, and an RPC that answered `sqlData`. */
function fake(flags: Row[], roundRoom = "room-a", sqlData: unknown = null) {
  const rpc = vi.fn(async () => ({ data: sqlData, error: null }));
  const from = vi.fn((table: string) =>
    table === "port_flags"
      ? { select: () => ({ eq: async () => ({ data: flags, error: null }) }) }
      : { select: () => ({ eq: () => ({ single: async () => ({ data: { room_id: roundRoom }, error: null }) }) }) },
  );
  return { supabase: { from, rpc } as unknown as SupabaseClient, rpc };
}

const api = () =>
  ({
    castReactionSpellCard: vi.fn(async () => ({ castId: "cast-api", version: 7 })),
    resolveCardSwap: vi.fn(async () => ({ closedRoundId: "round-api", version: 7 })),
  }) as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;

const on: Row[] = [{ room_id: null, enabled: true }];
const options = { targetPlayerId: "p-b", targetCastId: "c-1", spendAmount: 2 };
const castRpcArgs = { p_round_id: "r1", p_target_player_id: "p-b", p_target_cast_id: "c-1", p_spend_amount: 2 };

describe("castReactionSpellCard (slice 6b, round-scoped flag)", () => {
  it("keeps the RPC when the flag is off, and the cast id comes back", async () => {
    const { supabase, rpc } = fake([], "room-a", "cast-sql");
    const a = api();
    expect(await castReactionSpellCard(supabase, "r1", options, () => a)).toBe("cast-sql");
    expect(rpc).toHaveBeenCalledWith("cast_reaction_spell_card", castRpcArgs);
    expect(a.castReactionSpellCard).not.toHaveBeenCalled();
  });

  it("goes to the API when the global flag is on", async () => {
    const { supabase, rpc } = fake(on);
    const a = api();
    expect(await castReactionSpellCard(supabase, "r1", options, () => a)).toBe("cast-api");
    expect(a.castReactionSpellCard).toHaveBeenCalledWith("r1", options);
    expect(rpc).not.toHaveBeenCalled();
  });

  it("rolls back to the RPC when the flag is disabled", async () => {
    const { supabase, rpc } = fake([{ room_id: null, enabled: false }]);
    await castReactionSpellCard(supabase, "r1", options, () => api());
    expect(rpc).toHaveBeenCalledWith("cast_reaction_spell_card", castRpcArgs);
  });

  it("lets a Test Room row switch only its own room", async () => {
    const test = [{ room_id: "room-test", enabled: true }];
    const a1 = api();
    await castReactionSpellCard(fake(test, "room-test").supabase, "r1", options, () => a1);
    expect(a1.castReactionSpellCard).toHaveBeenCalledTimes(1);

    const elsewhere = fake(test, "room-a");
    const a2 = api();
    await castReactionSpellCard(elsewhere.supabase, "r1", options, () => a2);
    expect(a2.castReactionSpellCard).not.toHaveBeenCalled();
    expect(elsewhere.rpc).toHaveBeenCalledWith("cast_reaction_spell_card", castRpcArgs);
  });
});

describe("resolveCardSwap (slice 6b, room-scoped flag)", () => {
  it("keeps the RPC when the flag is off, and the closed round comes back", async () => {
    const { supabase, rpc } = fake([], "room-a", "round-sql");
    const a = api();
    expect(await resolveCardSwap(supabase, true, "room-a", () => a)).toBe("round-sql");
    expect(rpc).toHaveBeenCalledWith("resolve_card_swap", { p_keep_new: true, p_room_id: "room-a" });
    expect(a.resolveCardSwap).not.toHaveBeenCalled();
  });

  it("goes to the API when the global flag is on", async () => {
    const { supabase, rpc } = fake(on);
    const a = api();
    expect(await resolveCardSwap(supabase, false, "room-a", () => a)).toBe("round-api");
    expect(a.resolveCardSwap).toHaveBeenCalledWith("room-a", false);
    expect(rpc).not.toHaveBeenCalled();
  });

  it("stays on the RPC with no room id, even with the flag on", async () => {
    const { supabase, rpc } = fake(on);
    const a = api();
    await resolveCardSwap(supabase, true, undefined, () => a);
    expect(rpc).toHaveBeenCalledWith("resolve_card_swap", { p_keep_new: true, p_room_id: null });
    expect(a.resolveCardSwap).not.toHaveBeenCalled();
  });

  it("lets a Test Room row switch only its own room", async () => {
    const test = [{ room_id: "room-test", enabled: true }];
    const a1 = api();
    await resolveCardSwap(fake(test).supabase, true, "room-test", () => a1);
    expect(a1.resolveCardSwap).toHaveBeenCalledWith("room-test", true);

    const elsewhere = fake(test);
    const a2 = api();
    await resolveCardSwap(elsewhere.supabase, true, "room-a", () => a2);
    expect(a2.resolveCardSwap).not.toHaveBeenCalled();
    expect(elsewhere.rpc).toHaveBeenCalledWith("resolve_card_swap", { p_keep_new: true, p_room_id: "room-a" });
  });
});
