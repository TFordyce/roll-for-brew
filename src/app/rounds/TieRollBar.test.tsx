import { describe, expect, it, vi } from "vitest";
import { renderToStaticMarkup } from "react-dom/server";
import type { RoomActiveRound } from "@/lib/room/viewTypes";
import { cardRolloffOf } from "./cardRolloff";

vi.mock("@/app/rounds/RollInputPicker", () => ({
  RollInputPicker: () => <div>ROLL_PICKER</div>,
}));

const { TieRollBar } = await import("./TieRollBar");

// Issue #592: the tie prompt used to be a full-screen overlay with no
// dismiss — the page was dead while waiting for the other tied player, and
// an admin rolling for both sides could not reach anything. It is a bottom
// bar now: visible, never blocking.
describe("TieRollBar (issue #592)", () => {
  const base = { roundId: "r1", otherTiedNames: ["Test 2"] };

  it("waiting on the other player never renders a blocking overlay", () => {
    const html = renderToStaticMarkup(<TieRollBar {...base} ownRoll={12} rollInputMode={null} />);
    expect(html).toContain("Rolled!");
    expect(html).toContain("Waiting for Test 2");
    expect(html).not.toContain("fixed inset-0");
    expect(html).not.toContain('role="dialog"');
  });

  it("a tied player yet to roll sees the prompt and the roll picker in the bar", () => {
    const html = renderToStaticMarkup(
      <TieRollBar {...base} ownRoll={null} rollInputMode="in_app_only" />,
    );
    expect(html).toContain("Tied!");
    expect(html).toContain("Roll again to break the tie");
    expect(html).toContain("ROLL_PICKER");
    expect(html).not.toContain("fixed inset-0");
  });

  it.each([
    [{ swapRolloff: { end: "high", cardName: "Card" } }, "tied for highest with Test 2", "gives the low roll to whoever rolls lowest"],
    [{ swapRolloff: { end: "low", cardName: "Card" } }, "tied for lowest with Test 2", "gives the high roll to whoever rolls highest"],
    [{ teaMakerRolloff: { pick: "roll", cardName: "Card" } }, "tied for highest with Test 2", "makes whoever rolls lowest brew"],
    [{ teaMakerRolloff: { pick: "modifier", cardName: "Card" } }, "tied for highest modifier with Test 2", "makes whoever rolls lowest brew"],
    [{ teaMakerRolloff: { pick: "chooser", cardName: "Card" } }, "tied for lowest with Test 2", "lets whoever rolls lowest choose who makes tea"],
    [{ teaMakerRolloff: { pick: "number", cardName: "Card" } }, "tied for the declared number with Test 2", "makes whoever rolls lowest brew"],
    [{ teaMakerRolloff: { pick: "swap_highest", cardName: "Card" } }, "tied for highest modifier with Test 2", "takes the modifier from whoever rolls lowest"],
    [{ teaMakerRolloff: { pick: "swap_lowest", cardName: "Card" } }, "tied for lowest modifier with Test 2", "gives the highest modifier to whoever rolls highest"],
    [{ teaMakerRolloff: { pick: "bonus", cardName: "Card" } }, "tied for lowest with Test 2", "gives the bonus to whoever rolls lowest"],
  ] as [Partial<RoomActiveRound>, string, string][])("a card's roll-off %j says what the roll decides (issues #707, #709)", (active, tied, stakes) => {
    const html = renderToStaticMarkup(
      <TieRollBar {...base} ownRoll={null} rollInputMode="in_app_only" rolloff={cardRolloffOf(active as RoomActiveRound)} />,
    );
    expect(html).toContain(tied);
    expect(html).toContain(`Card ${stakes}.`);
    expect(html).not.toContain("break the tie");
  });
});
