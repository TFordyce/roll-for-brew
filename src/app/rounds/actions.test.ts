import { beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "@/lib/api/client";

const api = {
  startRound: vi.fn(),
  closeRound: vi.fn(),
  submitRoll: vi.fn(),
  submitManualRoll: vi.fn(),
  recordPendingSpellDraw: vi.fn(),
  drawPendingSpellCard: vi.fn(),
  drawPendingSpellCardManual: vi.fn(),
  getSpellCardCatalog: vi.fn(),
  resolveCardSwap: vi.fn(),
  resolvePendingSpellDieInApp: vi.fn(),
  confirmRoundReplay: vi.fn(),
  declineRoundReplay: vi.fn(),
};
const revalidatePath = vi.fn();
const advanceRound = vi.fn();

vi.mock("next/cache", () => ({ revalidatePath }));
vi.mock("@/lib/api/server", () => ({ serverApi: vi.fn(async () => api) }));
vi.mock("@/app/rounds/advanceRound", () => ({ advanceRound }));

const {
  closeRoundAction,
  confirmRoundReplayAction,
  declineRoundReplayAction,
  drawPendingSpellCardAction,
  drawPendingSpellCardManualAction,
  resolveCardSwapAction,
  resolvePendingSpellDieInAppAction,
  submitManualRollAction,
  submitRollAction,
} = await import("./actions");

function form(fields: Record<string, string>) {
  const fd = new FormData();
  for (const [k, v] of Object.entries(fields)) fd.set(k, v);
  return fd;
}

describe("rounds server actions stale-round guards & pipelines", () => {
  beforeEach(() => {
    for (const fn of Object.values(api)) fn.mockReset();
    revalidatePath.mockReset();
    advanceRound.mockReset();
  });

  it("closeRoundAction quietly revalidates on stale round instead of throwing or advancing", async () => {
    api.closeRound.mockRejectedValue(new ApiError("/rounds/r1/close", 409, "round_not_open_for_declarations"));
    await closeRoundAction(form({ roundId: "r1" }));
    expect(advanceRound).not.toHaveBeenCalled();
    expect(revalidatePath).toHaveBeenCalledWith("/");
    expect(revalidatePath).toHaveBeenCalledWith("/admin/test-room");
  });

  it("resolveCardSwapAction advances when a window closes and quietly refreshes on no_pending_swap_decision", async () => {
    api.resolveCardSwap.mockResolvedValue({ closedRoundId: "r1", version: 2 });
    await resolveCardSwapAction(form({ roomId: "room-1", keepNew: "true" }));
    expect(api.resolveCardSwap).toHaveBeenCalledWith("room-1", true);
    expect(advanceRound).toHaveBeenCalledWith(api, "r1", "reactionWindowChanged");

    advanceRound.mockReset();
    revalidatePath.mockReset();
    api.resolveCardSwap.mockRejectedValue(new ApiError("/rooms/room-1/card-swap", 409, "no_pending_swap_decision"));
    await resolveCardSwapAction(form({ roomId: "room-1", keepNew: "false" }));
    expect(advanceRound).not.toHaveBeenCalled();
    expect(revalidatePath).toHaveBeenCalledWith("/");
  });

  it("drawPendingSpellCardAction quietly refreshes on no_pending_spell_draw", async () => {
    api.drawPendingSpellCard.mockRejectedValue(new ApiError("/rounds/r1/draws", 409, "no_pending_spell_draw"));
    await drawPendingSpellCardAction(form({ roundId: "r1" }));
    expect(revalidatePath).toHaveBeenCalledWith("/");
  });

  it("resolvePendingSpellDieInAppAction quietly refreshes on no_pending_spell_die", async () => {
    api.resolvePendingSpellDieInApp.mockRejectedValue(
      new ApiError("/rounds/r1/casts/c1/die/roll", 409, "no_pending_spell_die"),
    );
    await resolvePendingSpellDieInAppAction(form({ roundId: "r1", castId: "c1" }));
    expect(advanceRound).not.toHaveBeenCalled();
    expect(revalidatePath).toHaveBeenCalledWith("/");
  });

  it("confirmRoundReplayAction and declineRoundReplayAction handle replay_decision_state stale races", async () => {
    api.confirmRoundReplay.mockRejectedValue(new ApiError("/rounds/r1/replay/confirm", 409, "replay_decision_state"));
    await confirmRoundReplayAction(form({ roundId: "r1" }));
    expect(revalidatePath).toHaveBeenCalledWith("/");

    revalidatePath.mockReset();
    api.declineRoundReplay.mockRejectedValue(new ApiError("/rounds/r1/replay/decline", 409, "replay_decision_state"));
    await declineRoundReplayAction(form({ roundId: "r1" }));
    expect(revalidatePath).toHaveBeenCalledWith("/");
  });

  it("confirmRoundReplayAction rethrows non-stale refusals such as replay_not_caster", async () => {
    api.confirmRoundReplay.mockRejectedValue(new ApiError("/rounds/r1/replay/confirm", 403, "replay_not_caster"));
    await expect(confirmRoundReplayAction(form({ roundId: "r1" }))).rejects.toThrow("replay_not_caster");
  });

  it("submitManualRollAction draws for what the die counts as, not the number typed in (issue #721)", async () => {
    api.submitManualRoll.mockResolvedValue({ value: 1, version: 4 });
    await submitManualRollAction(form({ roundId: "r1", value: "12" }));
    expect(api.recordPendingSpellDraw).toHaveBeenCalledWith("r1", "nat1");

    api.recordPendingSpellDraw.mockReset();
    api.submitManualRoll.mockResolvedValue({ value: 10, version: 5 });
    await submitManualRollAction(form({ roundId: "r1", value: "20" }));
    expect(api.recordPendingSpellDraw).not.toHaveBeenCalled();
  });

  it("submitRollAction and submitManualRollAction share the crit draw + advance pipeline", async () => {
    api.submitRoll.mockResolvedValue({ value: 20, version: 3 });
    await submitRollAction(form({ roundId: "r1" }));
    expect(api.recordPendingSpellDraw).toHaveBeenCalledWith("r1", "nat20");
    expect(advanceRound).toHaveBeenCalledWith(api, "r1", "layerRolled");

    api.recordPendingSpellDraw.mockReset();
    advanceRound.mockReset();
    api.submitManualRoll.mockResolvedValue({ value: 1, version: 4 });
    await submitManualRollAction(form({ roundId: "r1", value: "1" }));
    expect(api.submitManualRoll).toHaveBeenCalledWith("r1", 1);
    expect(api.recordPendingSpellDraw).toHaveBeenCalledWith("r1", "nat1");
    expect(advanceRound).toHaveBeenCalledWith(api, "r1", "layerRolled");
  });

  describe("drawPendingSpellCardManualAction", () => {
    const catalog = [{ cardId: "card-1", name: "Tea Leaf" }];

    it("rejects blank or unknown card names inline", async () => {
      expect(await drawPendingSpellCardManualAction({ status: "idle" }, form({ roundId: "r1", cardName: "  " }))).toEqual({
        status: "error",
        message: "Type the name of the card you drew.",
      });

      api.getSpellCardCatalog.mockResolvedValue(catalog);
      expect(
        await drawPendingSpellCardManualAction({ status: "idle" }, form({ roundId: "r1", cardName: "Bogus" })),
      ).toEqual({
        status: "error",
        message: 'No card in the deck is named "Bogus" — check the spelling.',
      });
    });

    it("matches case-insensitively, handles card_not_in_deck inline, and refreshes on stale draw", async () => {
      api.getSpellCardCatalog.mockResolvedValue(catalog);
      api.drawPendingSpellCardManual.mockResolvedValue({ instanceId: "i1", needsSwapDecision: false, version: 2 });
      expect(
        await drawPendingSpellCardManualAction({ status: "idle" }, form({ roundId: "r1", cardName: "  tea leaf " })),
      ).toEqual({ status: "idle" });
      expect(api.drawPendingSpellCardManual).toHaveBeenCalledWith("r1", "card-1");

      api.drawPendingSpellCardManual.mockRejectedValue(new ApiError("/rounds/r1/draws/manual", 409, "card_not_in_deck"));
      expect(
        await drawPendingSpellCardManualAction({ status: "idle" }, form({ roundId: "r1", cardName: "tea leaf" })),
      ).toEqual({
        status: "error",
        message: "Tea Leaf isn't currently in the deck (already held, or already drawn) — check with your table.",
      });

      revalidatePath.mockReset();
      api.drawPendingSpellCardManual.mockRejectedValue(
        new ApiError("/rounds/r1/draws/manual", 409, "no_pending_spell_draw"),
      );
      expect(
        await drawPendingSpellCardManualAction({ status: "idle" }, form({ roundId: "r1", cardName: "tea leaf" })),
      ).toEqual({ status: "idle" });
      expect(revalidatePath).toHaveBeenCalledWith("/");
    });
  });
});
