import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import type { ApiClient } from "../api/client";
import { drawPendingSpellCard, drawPendingSpellCardManual, drawSpellCardAs, recordPendingSpellDraw } from "./spellCards";

/** A Supabase client that fails the test if a wrapper touches it: every draw goes to the API. */
const supabase = new Proxy({}, { get: (_, k) => { throw new Error(`wrapper touched supabase.${String(k)}`); } }) as SupabaseClient;

const drew = { instanceId: "i-api", needsSwapDecision: true, version: 7 };

const api = () =>
  ({
    recordPendingSpellDraw: vi.fn(async () => ({ version: 7 })),
    drawPendingSpellCard: vi.fn(async () => drew),
    drawPendingSpellCardManual: vi.fn(async () => drew),
    drawSpellCardAs: vi.fn(async () => drew),
  }) as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;

const cases: [string, unknown[], (a: () => ApiClient) => Promise<unknown>][] = [
  ["recordPendingSpellDraw", ["r1", "nat20"], (a) => recordPendingSpellDraw(supabase, "r1", "nat20", a)],
  ["drawPendingSpellCard", ["r1"], (a) => drawPendingSpellCard(supabase, "r1", a)],
  ["drawPendingSpellCardManual", ["r1", "c1"], (a) => drawPendingSpellCardManual(supabase, "r1", "c1", a)],
  ["drawSpellCardAs", ["r1", "nat1", "p1", "c1"], (a) => drawSpellCardAs(supabase, "nat1", "r1", "p1", "c1", a)],
];

describe.each(cases)("%s", (method, apiArgs, call) => {
  it("goes to the API", async () => {
    const a = api();
    await call(() => a);
    expect(a[method]).toHaveBeenCalledWith(...apiArgs);
  });
});

describe("the drawn card", () => {
  it("comes back without the room version", async () => {
    expect(await drawPendingSpellCard(supabase, "r1", () => api())).toEqual({ instanceId: "i-api", needsSwapDecision: true });
  });

  it("is null when the API drew nothing", async () => {
    const a = api();
    (a.drawPendingSpellCard as ReturnType<typeof vi.fn>).mockResolvedValueOnce({ instanceId: null, needsSwapDecision: false, version: 8 });
    expect(await drawPendingSpellCard(supabase, "r1", () => a)).toBeNull();
  });
});
