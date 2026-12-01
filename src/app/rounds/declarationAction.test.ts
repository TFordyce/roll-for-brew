import { beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "@/lib/api/client";

const declareIn = vi.fn();
const declareInLate = vi.fn();
const withdrawDeclaration = vi.fn();
const advanceRound = vi.fn();
vi.mock("next/cache", () => ({ revalidatePath: vi.fn() }));
vi.mock("@/lib/supabase/server", () => ({ createClient: vi.fn(async () => ({})) }));
vi.mock("@/lib/supabase/rounds", () => ({
  closeRound: vi.fn(),
  declareIn,
  declareInLate,
  getRoundRoomId: vi.fn(async () => "room-1"),
  startRound: vi.fn(),
  withdrawDeclaration,
}));
vi.mock("@/lib/supabase/realtime", () => ({ broadcastRoomChanged: vi.fn() }));
vi.mock("@/app/rounds/advanceRound", () => ({ advanceRound }));

const { declareInAction, declareInLateAction, withdrawDeclarationAction } = await import("./actions");

function form(roundId = "r1") {
  const formData = new FormData();
  formData.set("roundId", roundId);
  return formData;
}

const notPresent = new ApiError(
  "/rounds/r1/declaration/late",
  403,
  "not_present_in_room",
  "You are not present in this round's room",
);

describe("declaration actions answer a refusal inline", () => {
  beforeEach(() => {
    declareIn.mockReset();
    declareInLate.mockReset();
    withdrawDeclaration.mockReset();
    advanceRound.mockReset();
  });

  it("shows a refused Late Declare's reason instead of throwing to the error boundary", async () => {
    declareInLate.mockRejectedValue(notPresent);
    expect(await declareInLateAction({ status: "idle" }, form())).toEqual({
      status: "error",
      message: "You are not present in this round's room",
    });
    expect(advanceRound).not.toHaveBeenCalled();
  });

  it("advances the round after an accepted Late Declare", async () => {
    declareInLate.mockResolvedValue(undefined);
    expect(await declareInLateAction({ status: "idle" }, form())).toEqual({ status: "idle" });
    expect(advanceRound).toHaveBeenCalledWith({}, "r1", "lateDeclared");
  });

  it("treats a stale-round race as a quiet refresh, not an error", async () => {
    declareInLate.mockRejectedValue(new ApiError("/x", 409, "round_closed_for_late_declare", "Round has moved on"));
    expect(await declareInLateAction({ status: "idle" }, form())).toEqual({ status: "idle" });
  });

  it("shows a refused declare-in or withdraw inline too", async () => {
    declareIn.mockRejectedValue(new ApiError("/x", 403, "not_present_in_room", "You are not present in this round's room"));
    withdrawDeclaration.mockRejectedValue(new Error("boom"));
    expect(await declareInAction({ status: "idle" }, form())).toEqual({
      status: "error",
      message: "You are not present in this round's room",
    });
    expect(await withdrawDeclarationAction({ status: "idle" }, form())).toEqual({ status: "error", message: "boom" });
  });
});
