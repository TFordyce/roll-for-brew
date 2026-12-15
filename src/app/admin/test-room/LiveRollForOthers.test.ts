import { describe, expect, it } from "vitest";
import { pendingOtherRollers } from "./LiveRollForOthers";

const namesByPlayerId = {
  ann: "Ann",
  bob: "bob@test.local",
  cat: "Cat",
};

describe("pendingOtherRollers", () => {
  it("returns empty when there is no active round", () => {
    expect(
      pendingOtherRollers({ room: { activeRound: null, namesByPlayerId }, viewer: { playerId: "ann" } }),
    ).toEqual([]);
  });

  it("returns expected rollers excluding the viewer and anyone who already rolled, falling back to playerId", () => {
    expect(
      pendingOtherRollers({
        room: {
          activeRound: {
            expectedRollerIds: ["ann", "bob", "cat", "dan"],
            rolledPlayerIds: ["cat"],
          },
          namesByPlayerId,
        },
        viewer: { playerId: "ann" },
      }),
    ).toEqual([
      { playerId: "bob", name: "bob@test.local" },
      { playerId: "dan", name: "dan" },
    ]);
  });

  it("returns empty when expectedRollerIds is empty (e.g. open round, compelled cast hold, or brew debt)", () => {
    expect(
      pendingOtherRollers({
        room: {
          activeRound: { expectedRollerIds: [], rolledPlayerIds: [] },
          namesByPlayerId,
        },
        viewer: { playerId: "ann" },
      }),
    ).toEqual([]);
  });
});
