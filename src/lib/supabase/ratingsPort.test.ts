import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import type { ApiClient } from "@/lib/api/client";
import { createApiClient } from "@/lib/api/client";
import { submitBrewRating, withdrawBrewRating } from "./brewRatings";
import { rateSpellCard, withdrawSpellCardRating } from "./spellCardRatings";

const supabase = {} as SupabaseClient;
function fakeApi() {
  return {
    submitBrewRating: vi.fn(async () => ({ id: "api-id" })),
    withdrawBrewRating: vi.fn(async () => {}),
    rateSpellCard: vi.fn(async () => ({ id: "api-id" })),
    withdrawSpellCardRating: vi.fn(async () => {}),
  } as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;
}

describe("rating wrappers call the API", () => {
  it("brew ratings", async () => {
    const api = fakeApi();
    expect(await submitBrewRating(supabase, "r1", 4, () => api)).toBe("api-id");
    expect(api.submitBrewRating).toHaveBeenCalledWith("r1", 4);
    await withdrawBrewRating(supabase, "r1", () => api);
    expect(api.withdrawBrewRating).toHaveBeenCalledWith("r1");
  });
  it("spell card ratings", async () => {
    const api = fakeApi();
    expect(await rateSpellCard(supabase, "c1", 5, () => api)).toBe("api-id");
    expect(api.rateSpellCard).toHaveBeenCalledWith("c1", 5);
    await withdrawSpellCardRating(supabase, "c1", () => api);
    expect(api.withdrawSpellCardRating).toHaveBeenCalledWith("c1");
  });
});

describe("rating API client calls", () => {
  it("PUT with a JSON body and DELETE hit the right paths", async () => {
    const f = vi.fn(async (_u: string, init?: RequestInit) =>
      init?.method === "DELETE" ? new Response(null, { status: 204 }) : new Response(JSON.stringify({ id: "x" }), { status: 200 }));
    const c = createApiClient("https://api.test", async () => "jwt", f as unknown as typeof fetch);
    expect(await c.submitBrewRating("r1", 3)).toEqual({ id: "x" });
    expect(f).toHaveBeenCalledWith("https://api.test/brew-ratings/r1", expect.objectContaining({ method: "PUT", body: JSON.stringify({ score: 3 }) }));
    await c.withdrawBrewRating("r1");
    expect(f).toHaveBeenCalledWith("https://api.test/brew-ratings/r1", expect.objectContaining({ method: "DELETE" }));
    await c.rateSpellCard("c1", 2);
    expect(f).toHaveBeenCalledWith("https://api.test/spell-card-ratings/c1", expect.objectContaining({ method: "PUT" }));
    await c.withdrawSpellCardRating("c1");
    expect(f).toHaveBeenCalledWith("https://api.test/spell-card-ratings/c1", expect.objectContaining({ method: "DELETE" }));
  });
});
