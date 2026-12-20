import { describe, expect, it, vi } from "vitest";
import type { AdvanceOutcomeResponse, ApiClient } from "./client";
import { advanceLayer, finalizeLayer } from "./roundAdvancement";

const roundId = "11111111-1111-4111-8111-111111111111";

const wireOutcome: AdvanceOutcomeResponse = {
  outcome: "brewer",
  layer: 0,
  brewerId: "p2",
  cupsMade: 1,
  rolls: [{ playerId: "p2", value: 6, discardedValue: null, enteredByAdmin: false }],
  replayPending: false,
};

const api = (payload: AdvanceOutcomeResponse = wireOutcome) => ({
  advanceLayer: vi.fn(async () => payload),
  finalizeLayer: vi.fn(async () => payload),
});

describe("round advancement wire parser", () => {
  it.each(["advanceLayer", "finalizeLayer"] as const)("%s calls the API and shapes its payload", async (fn) => {
    const a = api();
    const outcome = fn === "advanceLayer" ? await advanceLayer(a, roundId) : await finalizeLayer(a, roundId);
    expect(a[fn]).toHaveBeenCalledWith(roundId);
    expect(outcome).toMatchObject({ outcome: "brewer", layer: 0, brewerId: "p2", cupsMade: 1 });
  });

  it("carries the version of an API commit", async () => {
    expect((await advanceLayer(api({ ...wireOutcome, version: 7 }), roundId)).version).toBe(7);
    expect((await advanceLayer(api(), roundId)).version).toBeUndefined();
  });

  it("shapes a window-opened outcome with its nested finalization and layer rolls", async () => {
    const a = api({
      outcome: "windowOpened",
      layer: 0,
      windowClosed: true,
      finalization: wireOutcome,
      layerRolls: { layer: 0, rolls: wireOutcome.rolls! },
    });
    expect(await advanceLayer(a, roundId)).toMatchObject({
      outcome: "windowOpened",
      windowClosed: true,
      finalization: { outcome: "brewer", brewerId: "p2" },
      layerRolls: { layer: 0, rolls: [{ playerId: "p2", value: 6, discardedValue: null, enteredByAdmin: false }] },
    });
  });

  it("shapes a noop", async () => {
    const a = api({ outcome: "noop", reason: "window_open" });
    expect(await finalizeLayer(a, roundId)).toEqual({ outcome: "noop", reason: "window_open" });
  });

  it("lets an API failure through", async () => {
    const a = { advanceLayer: vi.fn(async () => { throw new Error("boom"); }) } as unknown as ApiClient;
    await expect(advanceLayer(a, roundId)).rejects.toThrow("boom");
  });
});
