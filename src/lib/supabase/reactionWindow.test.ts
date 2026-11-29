import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import type { ApiClient } from "../api/client";
import {
  castReactionSpellCard,
  closeReactionWindow,
  passReactionWindow,
  timeOutReactionWindow,
  voteSkipReactionWindow,
} from "./reactionWindow";
import { resolveCardSwap } from "./spellCards";

/** A Supabase client that fails the test if a wrapper touches it: every slice-6 command goes to the API. */
const supabase = new Proxy({}, { get: (_, k) => { throw new Error(`wrapper touched supabase.${String(k)}`); } }) as SupabaseClient;

const api = () =>
  ({
    passReactionWindow: vi.fn(async () => ({ closed: true, version: 7 })),
    voteSkipReactionWindow: vi.fn(async () => ({ closed: false, version: 7 })),
    timeOutReactionWindow: vi.fn(async () => ({ playerIds: ["p-api"], version: 7 })),
    closeReactionWindow: vi.fn(async () => ({ closed: true, version: 7 })),
    castReactionSpellCard: vi.fn(async () => ({ castId: "cast-api", version: 7 })),
    resolveCardSwap: vi.fn(async () => ({ closedRoundId: "round-api", version: 7 })),
  }) as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;

const options = { targetPlayerId: "p-b", targetCastId: "c-1", spendAmount: 2 };

const cases: [string, unknown[], unknown, (a: () => ApiClient) => Promise<unknown>][] = [
  ["passReactionWindow", ["r1"], true, (a) => passReactionWindow(supabase, "r1", a)],
  ["voteSkipReactionWindow", ["r1"], false, (a) => voteSkipReactionWindow(supabase, "r1", a)],
  ["timeOutReactionWindow", ["r1"], ["p-api"], (a) => timeOutReactionWindow(supabase, "r1", a)],
  ["closeReactionWindow", ["r1", "w1"], undefined, (a) => closeReactionWindow(supabase, "r1", "w1", a)],
  ["castReactionSpellCard", ["r1", options], "cast-api", (a) => castReactionSpellCard(supabase, "r1", options, a)],
  ["resolveCardSwap", ["room-a", false], "round-api", (a) => resolveCardSwap(supabase, false, "room-a", a)],
];

describe.each(cases)("%s", (method, apiArgs, expected, call) => {
  it("goes to the API and returns its answer without the room version", async () => {
    const a = api();
    expect(await call(() => a)).toEqual(expected);
    expect(a[method]).toHaveBeenCalledWith(...apiArgs);
  });
});
