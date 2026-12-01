import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, createApiClient, type ApiClient } from "@/lib/api/client";
import { allocateSpellCard, getCardAssignments, unassignSpellCard } from "./adminCards";
import { adminDeleteRound } from "./adminRounds";
import { endTestSession } from "./actingAs";

// Slice 8 retired its SQL at #564: every wrapper calls the API and never touches PostgREST.
function fake() {
  const rpc = vi.fn();
  const from = vi.fn();
  return { supabase: { from, rpc } as unknown as SupabaseClient, rpc, from };
}

const api = () =>
  ({
    adminGetCardAssignments: vi.fn(async () => [
      {
        cardId: "c1", name: "Kettle", tier: "rare", instanceId: "i1", location: "held",
        heldByPlayer: "p1", heldByDisplayName: "Pat", heldByEmail: "p@x", isTestCopy: false,
      },
    ]),
    adminAllocateSpellCard: vi.fn(async () => ({ instanceId: "i1", recipientPlayerId: "p2", drawRedirectOutcome: "redirected", isTestCopy: false })),
    adminUnassignSpellCard: vi.fn(async () => {}),
    adminDeleteRound: vi.fn(async () => ({ version: 3 })),
    endTestSession: vi.fn(async () => ({ version: 4 })),
  }) as unknown as ApiClient & Record<string, ReturnType<typeof vi.fn>>;

describe("admin card wrappers (slice 8, API only since #564)", () => {
  it("getCardAssignments maps the API rows", async () => {
    const f = fake();
    expect(await getCardAssignments(f.supabase, api)).toEqual([
      {
        cardId: "c1", name: "Kettle", tier: "rare", instanceId: "i1", location: "held",
        heldByPlayerId: "p1", heldByDisplayName: "Pat", heldByEmail: "p@x", isTestCopy: false,
      },
    ]);
    expect(f.rpc).not.toHaveBeenCalled();
    expect(f.from).not.toHaveBeenCalled();
  });

  it("allocateSpellCard calls the API", async () => {
    const a = api();
    const f = fake();
    expect(await allocateSpellCard(f.supabase, "c1", "p1", "beneficiary", () => a)).toEqual({ recipientPlayerId: "p2", drawRedirectOutcome: "redirected", isTestCopy: false });
    expect(a.adminAllocateSpellCard).toHaveBeenCalledWith("c1", "p1", "beneficiary");
    await allocateSpellCard(f.supabase, "c1", "p1", undefined, () => a);
    expect(a.adminAllocateSpellCard).toHaveBeenLastCalledWith("c1", "p1", null);
    expect(f.rpc).not.toHaveBeenCalled();
    expect(f.from).not.toHaveBeenCalled();
  });

  it("allocateSpellCard: an API refusal comes back in the rpc error's RFBnn shape", async () => {
    const refuse = (code: string, detail: string) => () =>
      ({ adminAllocateSpellCard: vi.fn(async () => { throw new ApiError("/x", 409, code, detail); }) }) as unknown as ApiClient;
    await expect(allocateSpellCard(fake().supabase, "c1", "p1", undefined, refuse("stale_biscuit_choice_required", "p-marker")))
      .rejects.toEqual({ code: "RFB57", message: "that player has a live Stale Biscuit mark", details: "p-marker" });
    await expect(allocateSpellCard(fake().supabase, "c1", "p1", undefined, refuse("card_already_held", "that card is already held by Pat")))
      .rejects.toMatchObject({ code: "RFB07", message: "that card is already held by Pat" });
    await expect(allocateSpellCard(fake().supabase, "c1", "p1", undefined, refuse("admin_required", "caller is not an admin")))
      .rejects.toBeInstanceOf(ApiError);
  });

  it("unassignSpellCard calls the API, RFB09 shape on refusal", async () => {
    const a = api();
    const f = fake();
    await unassignSpellCard(f.supabase, "c1", undefined, () => a);
    expect(a.adminUnassignSpellCard).toHaveBeenCalledWith("c1", undefined);
    await unassignSpellCard(f.supabase, "c1", "copy-1", () => a);
    expect(a.adminUnassignSpellCard).toHaveBeenLastCalledWith("c1", "copy-1");
    expect(f.rpc).not.toHaveBeenCalled();
    const refuse = () => ({ adminUnassignSpellCard: vi.fn(async () => { throw new ApiError("/x", 409, "card_not_assigned", "d"); }) }) as unknown as ApiClient;
    await expect(unassignSpellCard(f.supabase, "c1", undefined, refuse)).rejects.toMatchObject({ code: "RFB09" });
  });
});

describe("adminDeleteRound (slice 8, API only since #564)", () => {
  it("calls the API without reading flags or the round", async () => {
    const a = api();
    const f = fake();
    await adminDeleteRound(f.supabase, "r1", "dup", () => a);
    expect(a.adminDeleteRound).toHaveBeenCalledWith("r1", "dup");
    expect(f.rpc).not.toHaveBeenCalled();
    expect(f.from).not.toHaveBeenCalled();
  });

  it("an API refusal comes back in the rpc error's RFBnn shape", async () => {
    const refuse = () => ({ adminDeleteRound: vi.fn(async () => { throw new ApiError("/x", 403, "admin_required_delete_round", "caller is not an admin"); }) }) as unknown as ApiClient;
    await expect(adminDeleteRound(fake().supabase, "r1", "dup", refuse))
      .rejects.toEqual({ code: "RFB16", message: "caller is not an admin", details: "caller is not an admin" });
  });
});

describe("endTestSession (slice 8, API only since #564)", () => {
  it("calls the API without reading flags or the Test Room", async () => {
    const a = api();
    const f = fake();
    await endTestSession(f.supabase, () => a);
    expect(a.endTestSession).toHaveBeenCalledTimes(1);
    expect(f.rpc).not.toHaveBeenCalled();
    expect(f.from).not.toHaveBeenCalled();
  });
});

describe("admin API client calls", () => {
  it("hit the right paths with JSON bodies", async () => {
    const f = vi.fn(async (_u: string, init?: RequestInit) =>
      init?.method === "DELETE" ? new Response(null, { status: 204 }) : new Response(JSON.stringify([]), { status: 200 }));
    const c = createApiClient("https://api.test", async () => "jwt", f as unknown as typeof fetch);
    await c.adminGetCardAssignments();
    expect(f).toHaveBeenCalledWith("https://api.test/admin/card-assignments", expect.objectContaining({ method: "GET" }));
    await c.adminAllocateSpellCard("c1", "p1", null);
    expect(f).toHaveBeenCalledWith("https://api.test/admin/cards/c1/allocation", expect.objectContaining({
      method: "POST", body: JSON.stringify({ playerId: "p1", markChoice: null }),
    }));
    await c.adminUnassignSpellCard("c1");
    expect(f).toHaveBeenCalledWith("https://api.test/admin/cards/c1/allocation", expect.objectContaining({ method: "DELETE" }));
    await c.adminDeleteRound("r1", "dup");
    expect(f).toHaveBeenCalledWith("https://api.test/rounds/r1/admin-delete", expect.objectContaining({
      method: "POST", body: JSON.stringify({ reason: "dup" }),
    }));
    await c.endTestSession();
    expect(f).toHaveBeenCalledWith("https://api.test/test-room/end-session", expect.objectContaining({ method: "POST" }));
  });
});
