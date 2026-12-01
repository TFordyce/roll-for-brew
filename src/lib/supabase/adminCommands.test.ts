import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, createApiClient, type ApiClient } from "@/lib/api/client";
import { allocateSpellCard, getCardAssignments, unassignSpellCard } from "./adminCards";
import { adminDeleteRound } from "./adminRounds";
import { endTestSession } from "./actingAs";

type Row = { room_id: string | null; enabled: boolean };

/** Flag rows for any slice; a round in `room-a`; the Test Room `room-test`; an RPC returning `rpcData`. */
function fake(flags: Row[], rpcData: unknown = null) {
  const rpc = vi.fn(async () => ({ data: rpcData, error: null }));
  const from = vi.fn((table: string) =>
    table === "port_flags"
      ? { select: () => ({ eq: async () => ({ data: flags, error: null }) }) }
      : table === "rooms"
        ? { select: () => ({ eq: () => ({ limit: () => ({ maybeSingle: async () => ({ data: { id: "room-test" }, error: null }) }) }) }) }
        : { select: () => ({ eq: () => ({ single: async () => ({ data: { room_id: "room-a" }, error: null }) }) }) },
  );
  return { supabase: { from, rpc } as unknown as SupabaseClient, rpc };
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

const ON: Row[] = [{ room_id: null, enabled: true }];

describe("admin card wrappers (slice 8, #563)", () => {
  it("getCardAssignments: rpc when off, API mapped to the same shape when on", async () => {
    const a = api();
    const off = fake([], [{ card_id: "c1", name: "Kettle", tier: "rare", instance_id: "i1", location: "held", held_by_player: "p1", held_by_display_name: "Pat", held_by_email: "p@x" }]);
    const fromRpc = await getCardAssignments(off.supabase, () => a);
    expect(off.rpc).toHaveBeenCalledWith("admin_get_card_assignments");
    const on = fake(ON);
    expect(await getCardAssignments(on.supabase, () => a)).toEqual(fromRpc);
    expect(on.rpc).not.toHaveBeenCalled();
  });

  it("allocateSpellCard: rpc when off, API when on", async () => {
    const a = api();
    const off = fake([], [{ recipient_player_id: "p1", draw_redirect_outcome: null }]);
    expect(await allocateSpellCard(off.supabase, "c1", "p1", undefined, () => a)).toEqual({ recipientPlayerId: "p1", drawRedirectOutcome: null, isTestCopy: false });
    expect(off.rpc).toHaveBeenCalledWith("admin_allocate_spell_card", { p_card_id: "c1", p_player_id: "p1", p_mark_choice: null });
    const on = fake(ON);
    expect(await allocateSpellCard(on.supabase, "c1", "p1", "beneficiary", () => a)).toEqual({ recipientPlayerId: "p2", drawRedirectOutcome: "redirected", isTestCopy: false });
    expect(a.adminAllocateSpellCard).toHaveBeenCalledWith("c1", "p1", "beneficiary");
    expect(on.rpc).not.toHaveBeenCalled();
  });

  it("allocateSpellCard: an API refusal comes back in the rpc error's RFBnn shape", async () => {
    const refuse = (code: string, detail: string) => () =>
      ({ adminAllocateSpellCard: vi.fn(async () => { throw new ApiError("/x", 409, code, detail); }) }) as unknown as ApiClient;
    await expect(allocateSpellCard(fake(ON).supabase, "c1", "p1", undefined, refuse("stale_biscuit_choice_required", "p-marker")))
      .rejects.toEqual({ code: "RFB57", message: "that player has a live Stale Biscuit mark", details: "p-marker" });
    await expect(allocateSpellCard(fake(ON).supabase, "c1", "p1", undefined, refuse("card_already_held", "that card is already held by Pat")))
      .rejects.toMatchObject({ code: "RFB07", message: "that card is already held by Pat" });
    await expect(allocateSpellCard(fake(ON).supabase, "c1", "p1", undefined, refuse("admin_required", "caller is not an admin")))
      .rejects.toBeInstanceOf(ApiError);
  });

  it("unassignSpellCard: rpc when off, API when on, RFB09 shape on refusal", async () => {
    const a = api();
    const off = fake([]);
    await unassignSpellCard(off.supabase, "c1", undefined, () => a);
    expect(off.rpc).toHaveBeenCalledWith("admin_unassign_spell_card", { p_card_id: "c1" });
    const on = fake(ON);
    await unassignSpellCard(on.supabase, "c1", undefined, () => a);
    expect(a.adminUnassignSpellCard).toHaveBeenCalledWith("c1", undefined);
    await unassignSpellCard(on.supabase, "c1", "copy-1", () => a);
    expect(a.adminUnassignSpellCard).toHaveBeenLastCalledWith("c1", "copy-1");
    expect(on.rpc).not.toHaveBeenCalled();
    const refuse = () => ({ adminUnassignSpellCard: vi.fn(async () => { throw new ApiError("/x", 409, "card_not_assigned", "d"); }) }) as unknown as ApiClient;
    await expect(unassignSpellCard(on.supabase, "c1", undefined, refuse)).rejects.toMatchObject({ code: "RFB09" });
  });

  it("card flags read the global row only: a Test Room row alone does not switch them", async () => {
    const a = api();
    const testOnly = fake([{ room_id: "room-test", enabled: true }], []);
    await getCardAssignments(testOnly.supabase, () => a);
    expect(testOnly.rpc).toHaveBeenCalled();
    expect(a.adminGetCardAssignments).not.toHaveBeenCalled();
  });
});

describe("adminDeleteRound (slice 8, #563)", () => {
  it("rpc when off, API when on", async () => {
    const a = api();
    const off = fake([]);
    await adminDeleteRound(off.supabase, "r1", "dup", () => a);
    expect(off.rpc).toHaveBeenCalledWith("admin_delete_round", { p_round_id: "r1", p_reason: "dup" });
    const on = fake(ON);
    await adminDeleteRound(on.supabase, "r1", "dup", () => a);
    expect(a.adminDeleteRound).toHaveBeenCalledWith("r1", "dup");
    expect(on.rpc).not.toHaveBeenCalled();
  });

  it("is scoped by the round's room", async () => {
    const a = api();
    const otherRoom = fake([{ room_id: null, enabled: false }, { room_id: "room-b", enabled: true }]);
    await adminDeleteRound(otherRoom.supabase, "r1", "dup", () => a);
    expect(otherRoom.rpc).toHaveBeenCalled();
    const thisRoom = fake([{ room_id: null, enabled: false }, { room_id: "room-a", enabled: true }]);
    await adminDeleteRound(thisRoom.supabase, "r1", "dup", () => a);
    expect(a.adminDeleteRound).toHaveBeenCalledTimes(1);
  });

  it("an API refusal comes back in the rpc error's RFBnn shape", async () => {
    const refuse = () => ({ adminDeleteRound: vi.fn(async () => { throw new ApiError("/x", 403, "admin_required_delete_round", "caller is not an admin"); }) }) as unknown as ApiClient;
    await expect(adminDeleteRound(fake(ON).supabase, "r1", "dup", refuse))
      .rejects.toEqual({ code: "RFB16", message: "caller is not an admin", details: "caller is not an admin" });
  });
});

describe("endTestSession (slice 8, #563)", () => {
  it("rpc when off, API when the global row is on", async () => {
    const a = api();
    const off = fake([]);
    await endTestSession(off.supabase, () => a);
    expect(off.rpc).toHaveBeenCalledWith("end_test_session");
    const on = fake(ON);
    await endTestSession(on.supabase, () => a);
    expect(a.endTestSession).toHaveBeenCalledTimes(1);
    expect(on.rpc).not.toHaveBeenCalled();
  });

  it("the Test Room's row beats the global row", async () => {
    const a = api();
    const testOn = fake([{ room_id: null, enabled: false }, { room_id: "room-test", enabled: true }]);
    await endTestSession(testOn.supabase, () => a);
    expect(a.endTestSession).toHaveBeenCalledTimes(1);
    const testOff = fake([{ room_id: null, enabled: true }, { room_id: "room-test", enabled: false }]);
    await endTestSession(testOff.supabase, () => a);
    expect(testOff.rpc).toHaveBeenCalledWith("end_test_session");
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
