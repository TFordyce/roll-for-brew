import { describe, expect, it, vi } from "vitest";
import { ApiError, type ApiClient } from "./client";
import { getRoundRecap } from "./roundRecap";

const rawRecap = {
  resolved: false,
  layer_zero_outcome: null,
  trace: [],
  players: [{ player_id: "p", roll: 3, snapshot: 1, composed: 1, total: 4, nat: null, dice_reduced: false }],
  provisional: true,
  casts: [],
  scrapped_generations: [],
  layers: [{ player_id: "p", layer: 0, value: 3, modifier_snapshot: 1, discarded_value: null, entered_by_admin: false }],
  layer_participants: [],
  reaction_skips: [{ player_id: "q", reason: "vote" }],
};

describe("getRoundRecap", () => {
  it("parses the API's payload", async () => {
    const recap = await getRoundRecap({ getRoundRecap: async () => rawRecap } as unknown as ApiClient, "round");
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
