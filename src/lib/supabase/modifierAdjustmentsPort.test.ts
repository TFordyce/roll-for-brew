import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, createApiClient, type ApiClient } from "@/lib/api/client";
import {
  adminDeleteModifierAdjustment,
  deleteModifierAdjustment,
  getModifierBreakdown,
  getTodaysModifierAdjustments,
  listRecentModifierAdjustments,
  logModifierAdjustment,
} from "./modifierAdjustments";

const supabase = {} as SupabaseClient;
const refusing = (method: string, problem: string) =>
  ({ [method]: vi.fn(async () => { throw new ApiError("/x", 400, problem); }) }) as unknown as ApiClient;

const row = {
  id: "a1",
  targetPlayerId: "p1",
  targetDisplayName: "Pat",
  targetEmail: "pat@example.test",
  actorPlayerId: "p2",
  actorDisplayName: null,
  actorEmail: "sam@example.test",
  delta: "-2",
  reason: "why",
  createdAt: "2026-12-04T10:00:00Z",
};

describe("modifier adjustment commands call the API", () => {
  it("log, undo and admin delete", async () => {
    const api = {
      logModifierAdjustment: vi.fn(async () => ({ id: "api-id" })),
      deleteModifierAdjustment: vi.fn(async () => {}),
      adminDeleteModifierAdjustment: vi.fn(async () => {}),
    } as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;
    expect(await logModifierAdjustment(supabase, "p1", 2, "why", () => api)).toBe("api-id");
    expect(api.logModifierAdjustment).toHaveBeenCalledWith("p1", 2, "why");
    await deleteModifierAdjustment(supabase, "a1", () => api);
    expect(api.deleteModifierAdjustment).toHaveBeenCalledWith("a1");
    await adminDeleteModifierAdjustment(supabase, "a1", "dup", () => api);
    expect(api.adminDeleteModifierAdjustment).toHaveBeenCalledWith("a1", "dup");
  });

  it.each([
    ["adjustment_delta_zero", "RFB10"],
    ["adjustment_reason_required", "RFB11"],
    ["adjustment_target_not_in_room", "RFB12"],
  ])("log rethrows %s as %s, which the Settings action switches on", async (problem, sqlState) => {
    await expect(
      logModifierAdjustment(supabase, "p1", 0, "", () => refusing("logModifierAdjustment", problem)),
    ).rejects.toMatchObject({ code: sqlState });
  });

  it.each([
    ["admin_required_delete_adjustment", "RFB19", "only an admin can delete an adjustment"],
    ["delete_adjustment_reason_required", "RFB20", "a reason is required"],
    ["adjustment_not_found", "RFB21", "adjustment not found"],
  ])("admin delete rethrows %s as %s with a message the admin page shows", async (problem, sqlState, message) => {
    await expect(
      adminDeleteModifierAdjustment(supabase, "a1", "r", () => refusing("adminDeleteModifierAdjustment", problem)),
    ).rejects.toEqual({ code: sqlState, message, details: message });
  });
});

describe("modifier adjustment reads call the API", () => {
  it("today's adjustments and the recent list coerce delta to a number", async () => {
    const api = {
      getRoomModifierAdjustments: vi.fn(async () => [row]),
      listRecentModifierAdjustments: vi.fn(async () => [{ ...row, roomId: "room-a", roomDate: "2026-12-04" }]),
    } as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;
    expect(await getTodaysModifierAdjustments(supabase, "room-a", () => api)).toEqual([{ ...row, delta: -2 }]);
    expect(api.getRoomModifierAdjustments).toHaveBeenCalledWith("room-a");
    const recent = await listRecentModifierAdjustments(supabase, undefined, () => api);
    expect(recent[0]).toMatchObject({ roomDate: "2026-12-04", delta: -2 });
    expect(api.listRecentModifierAdjustments).toHaveBeenCalledWith(50);
  });

  it("the breakdown passes room then player and coerces each sum", async () => {
    const api = {
      getModifierBreakdown: vi.fn(async () => ({ cupsMade: "3", adjustments: -1, spellEffects: 0 })),
    } as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;
    expect(await getModifierBreakdown(supabase, "p1", "room-a", () => api)).toEqual({ cupsMade: 3, adjustments: -1, spellEffects: 0 });
    expect(api.getModifierBreakdown).toHaveBeenCalledWith("room-a", "p1");
  });
});

describe("modifier adjustment API client calls", () => {
  it("commands and reads hit the right paths", async () => {
    const f = vi.fn(async (u: string, init?: RequestInit) => {
      if (init?.method === "POST" && String(u).endsWith("/modifier-adjustments")) return new Response(JSON.stringify({ id: "x" }), { status: 200 });
      if (init?.method === "GET") return new Response(JSON.stringify([]), { status: 200 });
      return new Response(null, { status: 204 });
    });
    const c = createApiClient("https://api.test", async () => "jwt", f as unknown as typeof fetch);
    expect(await c.logModifierAdjustment("p1", -1, "why")).toEqual({ id: "x" });
    expect(f).toHaveBeenCalledWith("https://api.test/modifier-adjustments", expect.objectContaining({
      method: "POST", body: JSON.stringify({ targetPlayerId: "p1", delta: -1, reason: "why" }),
    }));
    await c.deleteModifierAdjustment("a1");
    expect(f).toHaveBeenCalledWith("https://api.test/modifier-adjustments/a1", expect.objectContaining({ method: "DELETE" }));
    await c.adminDeleteModifierAdjustment("a1", "dup");
    expect(f).toHaveBeenCalledWith("https://api.test/modifier-adjustments/a1/admin-delete", expect.objectContaining({
      method: "POST", body: JSON.stringify({ reason: "dup" }),
    }));
    await c.getRoomModifierAdjustments("room-a");
    expect(f).toHaveBeenCalledWith("https://api.test/rooms/room-a/modifier-adjustments", expect.objectContaining({ method: "GET" }));
    await c.listRecentModifierAdjustments(50);
    expect(f).toHaveBeenCalledWith("https://api.test/modifier-adjustments/recent?limit=50", expect.objectContaining({ method: "GET" }));
    await c.getModifierBreakdown("room-a", "p1");
    expect(f).toHaveBeenCalledWith("https://api.test/rooms/room-a/players/p1/modifier-breakdown", expect.objectContaining({ method: "GET" }));
  });
});
