import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, type ApiClient } from "../api/client";
import { castSpellCard, endActiveEffect, setSpellCastTarget } from "./spellCasts";

vi.mock("next/cache", () => ({ revalidatePath: vi.fn() }));
vi.mock("@/lib/supabase/server", () => ({ createClient: vi.fn() }));

type Row = { room_id: string | null; enabled: boolean };

/** Flag rows for any slice, a round that sits in `roundRoom`, and an RPC that cast c-sql. */
function fake(flags: Row[], roundRoom = "room-a") {
  const rpc = vi.fn(async () => ({ data: "c-sql", error: null }));
  const from = vi.fn((table: string) =>
    table === "port_flags"
      ? { select: () => ({ eq: async () => ({ data: flags, error: null }) }) }
      : { select: () => ({ eq: () => ({ single: async () => ({ data: { room_id: roundRoom }, error: null }) }) }) },
  );
  return { supabase: { from, rpc } as unknown as SupabaseClient, rpc };
}

const api = () =>
  ({
    castSpellCard: vi.fn(async () => ({ castId: "c-api", version: 7 })),
    setSpellCastTarget: vi.fn(async () => ({ version: 7 })),
    endActiveEffect: vi.fn(async () => ({ version: 7 })),
  }) as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;

const on: Row[] = [{ room_id: null, enabled: true }];
const options = { targetPlayerId: "p2", chosenPlayerIds: ["p3"], declaredNumber: 7, invokedCardName: "Yorkshire Terror" };

const cases: [string, string, Record<string, unknown>, unknown[], (s: SupabaseClient, a: () => ApiClient) => Promise<unknown>][] = [
  [
    "castSpellCard",
    "cast_spell_card",
    {
      p_round_id: "r1",
      p_target_player_id: "p2",
      p_chosen_player_ids: ["p3"],
      p_declared_number: 7,
      p_invoked_card_name: "Yorkshire Terror",
    },
    ["r1", options],
    (s, a) => castSpellCard(s, "r1", options, a),
  ],
  [
    "setSpellCastTarget",
    "set_spell_cast_target",
    { p_cast_id: "c1", p_target_player_id: "p2" },
    ["r1", "c1", "p2"],
    (s, a) => setSpellCastTarget(s, "r1", "c1", "p2", a),
  ],
  [
    "endActiveEffect",
    "end_active_effect",
    { p_round_id: "r1", p_effect_id: "e1" },
    ["r1", "e1"],
    (s, a) => endActiveEffect(s, "r1", "e1", a),
  ],
];

describe.each(cases)("%s", (method, rpcName, rpcArgs, apiArgs, call) => {
  it("keeps the RPC when the flag is off", async () => {
    const { supabase, rpc } = fake([]);
    const a = api();
    await call(supabase, () => a);
    expect(rpc).toHaveBeenCalledWith(rpcName, rpcArgs);
    expect(a[method]).not.toHaveBeenCalled();
  });

  it("goes to the API when the global flag is on", async () => {
    const { supabase, rpc } = fake(on);
    const a = api();
    await call(supabase, () => a);
    expect(a[method]).toHaveBeenCalledWith(...apiArgs);
    expect(rpc).not.toHaveBeenCalled();
  });

  it("rolls back to the RPC when the flag is disabled", async () => {
    const { supabase, rpc } = fake([{ room_id: null, enabled: false }]);
    await call(supabase, () => api());
    expect(rpc).toHaveBeenCalledWith(rpcName, rpcArgs);
  });

  it("lets a Test Room row switch only its own room", async () => {
    const test = [{ room_id: "room-test", enabled: true }];
    const inTest = fake(test, "room-test");
    const a1 = api();
    await call(inTest.supabase, () => a1);
    expect(a1[method]).toHaveBeenCalledTimes(1);

    const elsewhere = fake(test, "room-a");
    const a2 = api();
    await call(elsewhere.supabase, () => a2);
    expect(a2[method]).not.toHaveBeenCalled();
    expect(elsewhere.rpc).toHaveBeenCalledWith(rpcName, rpcArgs);
  });
});

describe("the cast id", () => {
  it("comes back from either path", async () => {
    expect(await castSpellCard(fake(on).supabase, "r1", {}, () => api())).toBe("c-api");
    expect(await castSpellCard(fake([]).supabase, "r1", {}, () => api())).toBe("c-sql");
  });
});

describe("a refused cast's message", () => {
  it("shows the API's detail with the function prefix stripped, as it did for the RPC", async () => {
    const { spellCastActionError } = await import("@/app/rounds/roundActionHelpers");
    const refusal = new ApiError("/rounds/r1/casts", 422, "invalid_cast_target", "cast_spell_card: this card cannot target yourself");
    expect(spellCastActionError(refusal)).toEqual({ status: "error", message: "this card cannot target yourself" });
    expect(spellCastActionError({ message: "cast_spell_card: caller is not holding a card" })).toEqual({
      status: "error",
      message: "caller is not holding a card",
    });
  });
});
