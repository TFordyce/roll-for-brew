import { beforeEach, describe, expect, it, vi } from "vitest";
import { renderToStaticMarkup } from "react-dom/server";
import type { RoomSwapRolloff } from "@/lib/room/viewTypes";

let swapRolloff: RoomSwapRolloff | undefined;
vi.mock("@/lib/room/RoomViewProvider", () => ({
  useRoomView: () => ({
    room: { activeRound: { roundId: "r1", swapRolloff } },
    viewer: { panels: { tieBanner: true } },
  }),
}));
vi.mock("@/app/rounds/RollInputPicker", () => ({ RollInputPicker: () => null }));

const { TieBanner } = await import("./TieBanner");

const tied = (playerId: string, displayName: string) => ({
  playerId, displayName, email: null, avatarUrl: null, modifier: 0, excludedAt: null,
});
const render = (selfPlayerId: string) =>
  renderToStaticMarkup(
    <TieBanner
      roundId="r1"
      tiedParticipants={[tied("a", "Ada"), tied("b", "Ben")]}
      selfPlayerId={selfPlayerId}
      ownRoll={null}
      rollInputMode={null}
    />,
  );

describe("TieBanner", () => {
  beforeEach(() => {
    swapRolloff = undefined;
  });

  it("a tie for who brews says they are rerolling", () => {
    expect(render("c")).toContain("Ada and Ben tied — rerolling…");
  });

  it("a Swap Roll-off tells spectators and the tied players what it is for (issue #707)", () => {
    swapRolloff = { end: "high", cardName: "Dunkin Disaster" };
    expect(render("c")).toContain("Ada and Ben tied for highest — rolling off for Dunkin Disaster…");
    expect(render("a")).toContain("You’re tied for highest with Ben");
  });
});
