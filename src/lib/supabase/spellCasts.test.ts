import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, type ApiClient } from "../api/client";
import { castSpellCard, endActiveEffect, setSpellCastTarget } from "./spellCasts";

vi.mock("next/cache", () => ({ revalidatePath: vi.fn() }));
vi.mock("@/lib/supabase/server", () => ({ createClient: vi.fn() }));

/** A Supabase client that fails the test if a wrapper touches it: every cast goes to the API. */
const supabase = new Proxy({}, { get: (_, k) => { throw new Error(`wrapper touched supabase.${String(k)}`); } }) as SupabaseClient;

const api = () =>
  ({
    castSpellCard: vi.fn(async () => ({ castId: "c-api", version: 7 })),
    setSpellCastTarget: vi.fn(async () => ({ version: 7 })),
    endActiveEffect: vi.fn(async () => ({ version: 7 })),
  }) as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;

const options = { targetPlayerId: "p2", chosenPlayerIds: ["p3"], declaredNumber: 7, invokedCardName: "Yorkshire Terror" };

const cases: [string, unknown[], (a: () => ApiClient) => Promise<unknown>][] = [
  ["castSpellCard", ["r1", options], (a) => castSpellCard(supabase, "r1", options, a)],
  ["setSpellCastTarget", ["r1", "c1", "p2"], (a) => setSpellCastTarget(supabase, "r1", "c1", "p2", a)],
  ["endActiveEffect", ["r1", "e1"], (a) => endActiveEffect(supabase, "r1", "e1", a)],
];

describe.each(cases)("%s", (method, apiArgs, call) => {
  it("goes to the API", async () => {
    const a = api();
    await call(() => a);
    expect(a[method]).toHaveBeenCalledWith(...apiArgs);
  });
});

describe("the cast id", () => {
  it("comes back from the API", async () => {
    expect(await castSpellCard(supabase, "r1", {}, () => api())).toBe("c-api");
  });
});

describe("a refused cast's message", () => {
  it("shows the API's detail with the function prefix stripped", async () => {
    const { spellCastActionError } = await import("@/app/rounds/roundActionHelpers");
    const refusal = new ApiError("/rounds/r1/casts", 422, "invalid_cast_target", "cast_spell_card: this card cannot target yourself");
    expect(spellCastActionError(refusal)).toEqual({ status: "error", message: "this card cannot target yourself" });
  });
});
