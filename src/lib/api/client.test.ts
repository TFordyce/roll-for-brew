import { describe, expect, it, vi } from "vitest";
import { ApiError, createApiClient } from "./client";

describe("createApiClient", () => {
  it("sends the JWT as Bearer and parses the body", async () => {
    const f = vi.fn(async () => new Response(JSON.stringify([]), { status: 200 }));
    const c = createApiClient("https://api.test/", async () => "jwt", f as unknown as typeof fetch);
    expect(await c.getRoomModifierAdjustments("room-a")).toEqual([]);
    expect(f).toHaveBeenCalledWith(
      "https://api.test/rooms/room-a/modifier-adjustments",
      expect.objectContaining({ headers: expect.objectContaining({ Authorization: "Bearer jwt" }) }),
    );
  });

  it("throws an ApiError carrying the problem's code and detail", async () => {
    const f = vi.fn(
      async () => new Response(JSON.stringify({ code: "backfill_no_layers", detail: "words", title: "t" }), { status: 400 }),
    );
    const c = createApiClient("https://api.test", async () => "jwt", f as unknown as typeof fetch);
    const error = await c.adminBackfillRound(["a"], []).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({ status: 400, code: "backfill_no_layers", detail: "words" });
    expect((error as Error).message).toBe("API /rounds/backfill failed: 400 backfill_no_layers");
  });

  it("POSTs room entry with no body and PUTs Acting As", async () => {
    const f = vi.fn(async (_u: string, init?: RequestInit) =>
      init?.method === "PUT" ? new Response(null, { status: 204 }) : new Response(JSON.stringify({ roomId: "r1" }), { status: 200 }),
    );
    const c = createApiClient("https://api.test", async () => "jwt", f as unknown as typeof fetch);
    expect(await c.enterTodaysRoom()).toEqual({ roomId: "r1" });
    expect(f.mock.calls[0]).not.toHaveProperty("1.body");
    await c.setActingAs("p2");
    expect(f).toHaveBeenLastCalledWith(
      "https://api.test/acting-as",
      expect.objectContaining({ method: "PUT", body: JSON.stringify({ targetPlayerId: "p2" }) }),
    );
  });

  it("hits the right paths for admin, whitelist, ratings, and modifier adjustments", async () => {
    const f = vi.fn(async (_u: string, init?: RequestInit) =>
      init?.method === "DELETE" ? new Response(null, { status: 204 }) : new Response(JSON.stringify({ id: "x", roundId: "r", added: [], alreadyWhitelisted: [] }), { status: 200 }),
    );
    const c = createApiClient("https://api.test", async () => "jwt", f as unknown as typeof fetch);

    await c.adminAllocateSpellCard("c1", "p1", null);
    expect(f).toHaveBeenLastCalledWith(
      "https://api.test/admin/cards/c1/allocation",
      expect.objectContaining({ method: "POST", body: JSON.stringify({ playerId: "p1", markChoice: null }) }),
    );
    await c.adminUnassignSpellCard("c1");
    expect(f).toHaveBeenLastCalledWith("https://api.test/admin/cards/c1/allocation", expect.objectContaining({ method: "DELETE" }));
    await c.adminDeleteRound("r1", "dup");
    expect(f).toHaveBeenLastCalledWith(
      "https://api.test/rounds/r1/admin-delete",
      expect.objectContaining({ method: "POST", body: JSON.stringify({ reason: "dup" }) }),
    );
    await c.adminAddToWhitelist(["a@x.test"]);
    expect(f).toHaveBeenLastCalledWith(
      "https://api.test/admin/whitelist",
      expect.objectContaining({ method: "POST", body: JSON.stringify({ emails: ["a@x.test"] }) }),
    );
    await c.adminRemoveFromWhitelist("a+b@x.test");
    expect(f).toHaveBeenLastCalledWith("https://api.test/admin/whitelist/a%2Bb%40x.test", expect.objectContaining({ method: "DELETE" }));
    await c.submitBrewRating("r1", 3);
    expect(f).toHaveBeenLastCalledWith(
      "https://api.test/brew-ratings/r1",
      expect.objectContaining({ method: "PUT", body: JSON.stringify({ score: 3 }) }),
    );
    await c.logModifierAdjustment("p1", -1, "why");
    expect(f).toHaveBeenLastCalledWith(
      "https://api.test/modifier-adjustments",
      expect.objectContaining({ method: "POST", body: JSON.stringify({ targetPlayerId: "p1", delta: -1, reason: "why" }) }),
    );
  });
});
