import { beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "@/lib/api/client";

const api = {
  setActingAs: vi.fn(),
  endTestSession: vi.fn(),
  submitRollAs: vi.fn(),
  submitManualRollAs: vi.fn(),
  drawSpellCardAs: vi.fn(),
};
const revalidatePath = vi.fn();
const advanceRound = vi.fn();

vi.mock("next/cache", () => ({ revalidatePath }));
vi.mock("@/lib/api/server", () => ({ serverApi: vi.fn(async () => api) }));
vi.mock("@/app/rounds/advanceRound", () => ({ advanceRound }));

const { setActingAsAction, submitManualRollAsAction, submitRollAsAction } = await import("./actions");

function form(fields: Record<string, string>) {
  const fd = new FormData();
  for (const [k, v] of Object.entries(fields)) fd.set(k, v);
  return fd;
}

describe("test-room server actions", () => {
  beforeEach(() => {
    for (const fn of Object.values(api)) fn.mockReset();
    revalidatePath.mockReset();
    advanceRound.mockReset();
  });

  it("submitRollAsAction runs the shared roll pipeline with forcedCardId on crits", async () => {
    api.submitRollAs.mockResolvedValue({ value: 1, version: 2 });
    await submitRollAsAction(form({ roundId: "r1", playerId: "p2", forcedCardId: "card-9" }));

    expect(api.submitRollAs).toHaveBeenCalledWith("r1", "p2");
    expect(api.drawSpellCardAs).toHaveBeenCalledWith("r1", "nat1", "p2", "card-9");
    expect(advanceRound).toHaveBeenCalledWith(api, "r1", "layerRolled");
    expect(revalidatePath).toHaveBeenCalledWith("/");
    expect(revalidatePath).toHaveBeenCalledWith("/admin/test-room");
  });

  it("submitManualRollAsAction draws for what the die counts as, not the number typed in (issue #721)", async () => {
    api.submitManualRollAs.mockResolvedValue({ value: 1, version: 3 });
    await submitManualRollAsAction(form({ roundId: "r1", playerId: "p2", value: "12" }));
    expect(api.drawSpellCardAs).toHaveBeenCalledWith("r1", "nat1", "p2", undefined);
  });

  it("submitManualRollAsAction skips crit draws on non-crit values and handles stale rounds", async () => {
    api.submitManualRollAs.mockResolvedValue({ value: 14, version: 3 });
    await submitManualRollAsAction(form({ roundId: "r1", playerId: "p2", value: "14" }));

    expect(api.submitManualRollAs).toHaveBeenCalledWith("r1", "p2", 14);
    expect(api.drawSpellCardAs).not.toHaveBeenCalled();
    expect(advanceRound).toHaveBeenCalledWith(api, "r1", "layerRolled");

    advanceRound.mockReset();
    revalidatePath.mockReset();
    api.submitManualRollAs.mockRejectedValue(new ApiError("/rounds/r1/rolls/manual/as", 409, "not_expected_roller"));
    await submitManualRollAsAction(form({ roundId: "r1", playerId: "p2", value: "20" }));

    expect(api.drawSpellCardAs).not.toHaveBeenCalled();
    expect(advanceRound).not.toHaveBeenCalled();
    expect(revalidatePath).toHaveBeenCalledWith("/");
  });

  it("validates required FormData fields", async () => {
    await expect(setActingAsAction(new FormData())).rejects.toThrow("setActingAsAction: missing targetPlayerId");
    await expect(submitManualRollAsAction(form({ roundId: "r1", playerId: "p2", value: "abc" }))).rejects.toThrow(
      "submitManualRollAsAction: value must be a whole number",
    );
  });
});
