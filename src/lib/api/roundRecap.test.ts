import { describe, expect, it, vi } from "vitest";
import { ApiError, type ApiClient, type RoundRecapResponse } from "./client";
import { getRoundRecap } from "./roundRecap";

const wireRecap: RoundRecapResponse = {
  resolved: false,
  layerZeroOutcome: null,
  trace: [],
  players: [{ playerId: "p", roll: 3, snapshot: 1, composed: 1, total: 4, nat: null, diceReduced: false }],
  provisional: true,
  casts: [],
  scrappedGenerations: [],
  layers: [{ playerId: "p", layer: 0, value: 3, modifierSnapshot: 1, discardedValue: null, enteredByAdmin: false }],
  layerParticipants: [],
  reactionSkips: [{ playerId: "q", reason: "vote" }],
  swapRolloffs: [],
  teaMakerRolloffLayers: [],
};

describe("getRoundRecap", () => {
  it("parses the API's payload", async () => {
    const recap = await getRoundRecap({ getRoundRecap: async () => wireRecap }, "round");
    expect(recap).toMatchObject({
      provisional: true,
      summary: [{ playerId: "p", roll: 3, snapshot: 1, composed: 1, total: 4, nat: null, diceReduced: false }],
      reactionSkips: [{ playerId: "q", reason: "vote" }],
    });
  });

  it.each(["recap_not_in_room", "round_not_found"])("reads %s as no recap without logging", async (code) => {
    const log = vi.spyOn(console, "error").mockImplementation(() => {});
    const api = { getRoundRecap: async () => { throw new ApiError("/x", 403, code); } } as unknown as ApiClient;
    expect(await getRoundRecap(api, "round")).toBeNull();
    expect(log).not.toHaveBeenCalled();
    log.mockRestore();
  });

  it("logs any other API failure and still shows no recap", async () => {
    const log = vi.spyOn(console, "error").mockImplementation(() => {});
    const api = { getRoundRecap: async () => { throw new ApiError("/x", 500, "internal_error"); } } as unknown as ApiClient;
    expect(await getRoundRecap(api, "round")).toBeNull();
    expect(log).toHaveBeenCalledOnce();
    log.mockRestore();
  });
});
