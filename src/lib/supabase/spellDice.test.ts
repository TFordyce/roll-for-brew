import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, type ApiClient } from "../api/client";
import { spendCourageToken } from "./reactionWindow";
import { resolvePendingSpellDieInApp, resolvePendingSpellDieManual, setTeaPartyRevoltTarget } from "./spellCasts";

vi.mock("next/cache", () => ({ revalidatePath: vi.fn() }));
vi.mock("@/lib/supabase/server", () => ({ createClient: vi.fn() }));

/** A Supabase client that fails the test if a wrapper touches it: every command goes to the API. */
const supabase = new Proxy({}, { get: (_, k) => { throw new Error(`wrapper touched supabase.${String(k)}`); } }) as SupabaseClient;

const api = () =>
  ({
    resolvePendingSpellDieInApp: vi.fn(async () => ({ value: 5, version: 7 })),
    resolvePendingSpellDieManual: vi.fn(async () => ({ version: 7 })),
    setTeaPartyRevoltTarget: vi.fn(async () => ({ version: 7 })),
    spendCourageToken: vi.fn(async () => ({ castId: "c-api", version: 7 })),
  }) as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;

const cases: [string, unknown[], (a: () => ApiClient) => Promise<unknown>][] = [
  ["resolvePendingSpellDieInApp", ["r1", "c1"], (a) => resolvePendingSpellDieInApp(supabase, "r1", "c1", a)],
  ["resolvePendingSpellDieManual", ["r1", "c1", 4], (a) => resolvePendingSpellDieManual(supabase, "r1", "c1", 4, a)],
  ["setTeaPartyRevoltTarget", ["r1", "p2"], (a) => setTeaPartyRevoltTarget(supabase, "r1", "p2", a)],
  ["spendCourageToken", ["r1"], (a) => spendCourageToken(supabase, "r1", a)],
];

describe.each(cases)("%s", (method, apiArgs, call) => {
  it("goes to the API", async () => {
    const a = api();
    await call(() => a);
    expect(a[method]).toHaveBeenCalledWith(...apiArgs);
  });
});

describe("what comes back", () => {
  it("the rolled die total", async () => {
    expect(await resolvePendingSpellDieInApp(supabase, "r1", "c1", () => api())).toBe(5);
  });

  it("the spend's cast id", async () => {
    expect(await spendCourageToken(supabase, "r1", () => api())).toBe("c-api");
  });
});

describe("a refused manual die total", () => {
  it("shows the API's detail with the function prefix stripped", async () => {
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
