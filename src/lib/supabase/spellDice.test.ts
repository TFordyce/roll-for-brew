import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, type ApiClient } from "../api/client";
import { spendCourageToken } from "./reactionWindow";
import { resolvePendingSpellDieInApp, resolvePendingSpellDieManual, setTeaPartyRevoltTarget } from "./spellCasts";

vi.mock("next/cache", () => ({ revalidatePath: vi.fn() }));
vi.mock("@/lib/supabase/server", () => ({ createClient: vi.fn() }));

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
    resolvePendingSpellDieInApp: vi.fn(async () => ({ value: 5, version: 7 })),
    resolvePendingSpellDieManual: vi.fn(async () => ({ version: 7 })),
    setTeaPartyRevoltTarget: vi.fn(async () => ({ version: 7 })),
    spendCourageToken: vi.fn(async () => ({ castId: "c-api", version: 7 })),
  }) as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;

const on: Row[] = [{ room_id: null, enabled: true }];

const cases: [string, string, Record<string, unknown>, unknown[], (s: SupabaseClient, a: () => ApiClient) => Promise<unknown>][] = [
  [
    "resolvePendingSpellDieInApp",
    "resolve_pending_spell_die_in_app",
    { p_cast_id: "c1" },
    ["r1", "c1"],
    (s, a) => resolvePendingSpellDieInApp(s, "r1", "c1", a),
  ],
  [
    "resolvePendingSpellDieManual",
    "resolve_pending_spell_die_manual",
    { p_cast_id: "c1", p_value: 4 },
    ["r1", "c1", 4],
    (s, a) => resolvePendingSpellDieManual(s, "r1", "c1", 4, a),
  ],
  [
    "setTeaPartyRevoltTarget",
    "set_tea_party_revolt_target",
    { p_round_id: "r1", p_target_player_id: "p2" },
    ["r1", "p2"],
    (s, a) => setTeaPartyRevoltTarget(s, "r1", "p2", a),
  ],
  ["spendCourageToken", "spend_courage_token", { p_round_id: "r1" }, ["r1"], (s, a) => spendCourageToken(s, "r1", a)],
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

describe("what comes back", () => {
  it("the rolled die total comes back from either path", async () => {
    expect(await resolvePendingSpellDieInApp(fake(on).supabase, "r1", "c1", () => api())).toBe(5);
    expect(await resolvePendingSpellDieInApp(fake([], "room-a", 3).supabase, "r1", "c1", () => api())).toBe(3);
  });

  it("the spend's cast id comes back from either path", async () => {
    expect(await spendCourageToken(fake(on).supabase, "r1", () => api())).toBe("c-api");
    expect(await spendCourageToken(fake([], "room-a", "c-sql").supabase, "r1", () => api())).toBe("c-sql");
  });
});

describe("a refused manual die total", () => {
  it("shows the API's detail with the function prefix stripped, as it did for the RPC", async () => {
    const { spellCastActionError } = await import("@/app/rounds/roundActionHelpers");
    const refusal = new ApiError(
      "/rounds/r1/casts/c1/die",
      400,
      "die_value_out_of_range",
      "resolve_pending_spell_die_manual: value must be between 1 and 6",
    );
    expect(spellCastActionError(refusal)).toEqual({ status: "error", message: "value must be between 1 and 6" });
  });
});
