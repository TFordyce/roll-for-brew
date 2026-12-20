import { beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "@/lib/api/client";

const api = {
  adminAllocateSpellCard: vi.fn(),
  adminUnassignSpellCard: vi.fn(),
};
vi.mock("next/cache", () => ({ revalidatePath: vi.fn() }));
vi.mock("@/lib/api/server", () => ({ serverApi: vi.fn(async () => api) }));

const { allocateSpellCardAction, unassignSpellCardAction } = await import("./actions");

function submit(fields: Record<string, string>) {
  const formData = new FormData();
  for (const [k, v] of Object.entries(fields)) formData.set(k, v);
  return allocateSpellCardAction({ status: "idle" }, formData);
}

describe("allocateSpellCardAction with a live Stale Biscuit mark (issue #471)", () => {
  beforeEach(() => {
    api.adminAllocateSpellCard.mockReset();
  });

  it("turns stale_biscuit_choice_required into a mark warning naming the beneficiary", async () => {
    api.adminAllocateSpellCard.mockRejectedValue(
      new ApiError("/admin/cards/c1/allocation", 409, "stale_biscuit_choice_required", "p-marker"),
    );

    expect(await submit({ cardId: "c1", playerId: "p-target" })).toEqual({
      status: "mark_warning",
      playerId: "p-target",
      beneficiaryId: "p-marker",
      message: "That player has a live Stale Biscuit mark.",
    });
    expect(api.adminAllocateSpellCard).toHaveBeenCalledWith("c1", "p-target", null);
  });

  it("cancel allocates nothing", async () => {
    expect(await submit({ cardId: "c1", playerId: "p-target", markChoice: "cancel" })).toEqual({ status: "idle" });
    expect(api.adminAllocateSpellCard).not.toHaveBeenCalled();
  });

  it.each(["target", "beneficiary"] as const)("passes the %s choice through", async (choice) => {
    api.adminAllocateSpellCard.mockResolvedValue({ recipientPlayerId: "p-target", drawRedirectOutcome: null, isTestCopy: false });

    expect(await submit({ cardId: "c1", playerId: "p-target", markChoice: choice })).toEqual({ status: "idle" });
    expect(api.adminAllocateSpellCard).toHaveBeenCalledWith("c1", "p-target", choice);
  });

  it("says so when the beneficiary option fizzled", async () => {
    api.adminAllocateSpellCard.mockResolvedValue({ recipientPlayerId: "p-target", drawRedirectOutcome: "fizzled", isTestCopy: false });

    const state = await submit({ cardId: "c1", playerId: "p-target", markChoice: "beneficiary" });
    expect(state).toMatchObject({ status: "notice", message: expect.stringContaining("fizzled") });
  });

  it("a mark spent since the warning (stale_biscuit_mark_gone) is a retryable error", async () => {
    api.adminAllocateSpellCard.mockRejectedValue(
      new ApiError("/admin/cards/c1/allocation", 409, "stale_biscuit_mark_gone", "that player no longer has a live Stale Biscuit mark"),
    );

    expect(await submit({ cardId: "c1", playerId: "p-target", markChoice: "beneficiary" })).toEqual({
      status: "error",
      message: "That player no longer has a live Stale Biscuit mark.",
    });
  });
});

describe("test copies (issue #644)", () => {
  beforeEach(() => {
    api.adminAllocateSpellCard.mockReset();
    api.adminUnassignSpellCard.mockReset();
  });

  it("says a test copy was made and the real card was not touched", async () => {
    api.adminAllocateSpellCard.mockResolvedValue({ recipientPlayerId: "test-player-1", drawRedirectOutcome: null, isTestCopy: true });

    const state = await submit({ cardId: "c1", playerId: "test-player-1" });
    expect(state).toMatchObject({ status: "notice", message: expect.stringContaining("Test copy created") });
  });

  it("unassign passes a copy's instance through, and none for a real card", async () => {
    const form = (fields: Record<string, string>) => {
      const formData = new FormData();
      for (const [k, v] of Object.entries(fields)) formData.set(k, v);
      return formData;
    };
    await unassignSpellCardAction(form({ cardId: "c1", instanceId: "copy-1" }));
    expect(api.adminUnassignSpellCard).toHaveBeenLastCalledWith("c1", "copy-1");
    await unassignSpellCardAction(form({ cardId: "c1" }));
    expect(api.adminUnassignSpellCard).toHaveBeenLastCalledWith("c1", undefined);
  });
});
