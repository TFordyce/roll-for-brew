import { describe, expect, it, vi } from "vitest";
import { ApiError, createApiClient } from "./client";
import { withSqlStates } from "./sqlState";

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
  it("throws on a problem response", async () => {
    const f = vi.fn(async () => new Response(JSON.stringify({ code: "unauthenticated" }), { status: 401 }));
    const c = createApiClient("https://api.test", async () => "jwt", f as unknown as typeof fetch);
    await expect(c.getRoomModifierAdjustments("room-a")).rejects.toThrow(/401 unauthenticated/);
  });
});

describe("withSqlStates", () => {
  it("rethrows a named refusal as its SQLSTATE, with the problem detail or the fallback message", async () => {
    const refuse = (detail?: string) => async () => {
      throw new ApiError("/x", 409, "order_window_closed", detail);
    };
    await expect(withSqlStates(refuse("too late"), { order_window_closed: "RFB30" })).rejects.toEqual({
      code: "RFB30", message: "too late", details: "too late",
    });
    await expect(withSqlStates(refuse(), { order_window_closed: "RFB30" }, { RFB30: "closed" })).rejects.toEqual({
      code: "RFB30", message: "closed", details: "closed",
    });
  });
  it("rethrows anything else unchanged and passes a result through", async () => {
    const other = new ApiError("/x", 500, "internal_error");
    await expect(withSqlStates(async () => { throw other; }, { order_window_closed: "RFB30" })).rejects.toBe(other);
    expect(await withSqlStates(async () => 7, {})).toBe(7);
  });
});
