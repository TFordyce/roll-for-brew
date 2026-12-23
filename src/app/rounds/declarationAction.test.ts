import { beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "@/lib/api/client";

const api = {
  closeRound: vi.fn(),
  declareIn: vi.fn(),
  declareInLate: vi.fn(),
  startRound: vi.fn(),
  withdrawDeclaration: vi.fn(),
};
const advanceRound = vi.fn();
vi.mock("next/cache", () => ({ revalidatePath: vi.fn() }));
vi.mock("@/lib/api/server", () => ({ serverApi: vi.fn(async () => api) }));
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
  "caller is not present in this round's room",
);

describe("declaration actions answer a refusal inline", () => {
  beforeEach(() => {
    api.declareIn.mockReset();
    api.declareInLate.mockReset();
    api.withdrawDeclaration.mockReset();
    advanceRound.mockReset();
  });

  it("shows a refused Late Declare's reason instead of throwing to the error boundary", async () => {
    api.declareInLate.mockRejectedValue(notPresent);
    expect(await declareInLateAction({ status: "idle" }, form())).toEqual({
      status: "error",
      message: "You are not present in this round's room.",
    });
    expect(advanceRound).not.toHaveBeenCalled();
  });

  it("advances the round after an accepted Late Declare", async () => {
    api.declareInLate.mockResolvedValue({ version: 2 });
    expect(await declareInLateAction({ status: "idle" }, form())).toEqual({ status: "idle" });
    expect(advanceRound).toHaveBeenCalledWith(api, "r1", "lateDeclared");
  });

  it("treats a stale-round race as a quiet refresh, not an error", async () => {
    api.declareInLate.mockRejectedValue(new ApiError("/x", 409, "round_closed_for_late_declare", "Round has moved on"));
    expect(await declareInLateAction({ status: "idle" }, form())).toEqual({ status: "idle" });
  });

  it("shows a refused declare-in or withdraw inline too", async () => {
    api.declareIn.mockRejectedValue(new ApiError("/x", 403, "not_present_in_room", "caller is not present in this round's room"));
    api.withdrawDeclaration.mockRejectedValue(new Error("boom"));
    expect(await declareInAction({ status: "idle" }, form())).toEqual({
      status: "error",
      message: "You are not present in this round's room.",
    });
    expect(await withdrawDeclarationAction({ status: "idle" }, form())).toEqual({ status: "error", message: "boom" });
  });
});
