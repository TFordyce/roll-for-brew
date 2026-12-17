import { describe, expect, it, vi } from "vitest";
import type { LayerOutcome } from "@/lib/api/roundAdvancement";
import { advanceRound, type AdvanceRoundApi, type AdvanceRoundDeps, type AdvanceRoundEvent } from "./advanceRound";

const api = {} as AdvanceRoundApi;

function fakeDeps(outcome: LayerOutcome): AdvanceRoundDeps {
  return {
    advanceLayer: vi.fn(async () => outcome),
    finalizeLayer: vi.fn(async () => outcome),
  };
}

const noop: LayerOutcome = { outcome: "noop", reason: "window_open" };

describe("advanceRound", () => {
  it("reactionWindowChanged reaches finalizeLayer and never advanceLayer", async () => {
    const deps = fakeDeps(noop);

    const result = await advanceRound(api, "round-1", "reactionWindowChanged", deps);

    expect(result).toEqual(noop);
    expect(deps.finalizeLayer).toHaveBeenCalledTimes(1);
    expect(deps.finalizeLayer).toHaveBeenCalledWith(api, "round-1");
    expect(deps.advanceLayer).not.toHaveBeenCalled();
  });

  it.each<AdvanceRoundEvent>([
    "layerRolled",
    "pendingDieResolved",
    "deferredTargetSet",
    "revoltPickMade",
    "stallCleared",
    "roundClosed",
    "lateDeclared",
  ])("%s reaches advanceLayer and never finalizeLayer directly", async (event) => {
    const deps = fakeDeps(noop);

    const result = await advanceRound(api, "round-1", event, deps);

    expect(result).toEqual(noop);
    expect(deps.advanceLayer).toHaveBeenCalledTimes(1);
    expect(deps.advanceLayer).toHaveBeenCalledWith(api, "round-1");
    expect(deps.finalizeLayer).not.toHaveBeenCalled();
  });
});
