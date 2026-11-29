import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import type { ApiClient } from "../api/client";
import {
  closeReactionWindow,
  passReactionWindow,
  timeOutReactionWindow,
  voteSkipReactionWindow,
} from "./reactionWindow";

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
    passReactionWindow: vi.fn(async () => ({ closed: true, version: 7 })),
    voteSkipReactionWindow: vi.fn(async () => ({ closed: true, version: 7 })),
    timeOutReactionWindow: vi.fn(async () => ({ playerIds: ["p-api"], version: 7 })),
    closeReactionWindow: vi.fn(async () => ({ closed: true, version: 7 })),
  }) as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;

const on: Row[] = [{ room_id: null, enabled: true }];

const cases: [string, string, Record<string, unknown>, unknown[], (s: SupabaseClient, a: () => ApiClient) => Promise<unknown>][] = [
  ["passReactionWindow", "pass_reaction_window", { p_round_id: "r1" }, ["r1"], (s, a) => passReactionWindow(s, "r1", a)],
  ["voteSkipReactionWindow", "vote_skip_reaction_window", { p_round_id: "r1" }, ["r1"], (s, a) => voteSkipReactionWindow(s, "r1", a)],
  ["timeOutReactionWindow", "time_out_reaction_window", { p_round_id: "r1" }, ["r1"], (s, a) => timeOutReactionWindow(s, "r1", a)],
  [
    "closeReactionWindow",
    "close_reaction_window",
    { p_window_id: "w1" },
    ["r1", "w1"],
    (s, a) => closeReactionWindow(s, "r1", "w1", a),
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

describe("what comes back", () => {
  it("whether the window closed comes back from either path", async () => {
    expect(await passReactionWindow(fake(on).supabase, "r1", () => api())).toBe(true);
    expect(await passReactionWindow(fake([], "room-a", false).supabase, "r1", () => api())).toBe(false);
    expect(await voteSkipReactionWindow(fake(on).supabase, "r1", () => api())).toBe(true);
    expect(await voteSkipReactionWindow(fake([], "room-a", false).supabase, "r1", () => api())).toBe(false);
  });

  it("the auto-passed players come back from either path", async () => {
    expect(await timeOutReactionWindow(fake(on).supabase, "r1", () => api())).toEqual(["p-api"]);
    expect(await timeOutReactionWindow(fake([], "room-a", ["p-sql"]).supabase, "r1", () => api())).toEqual(["p-sql"]);
  });
});
