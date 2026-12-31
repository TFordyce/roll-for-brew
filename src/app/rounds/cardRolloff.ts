import type { RoomActiveRound } from "@/lib/room/viewTypes";

export type CardRolloff = { cardName: string; tiedFor: string; stakes: string };

const PICKS: Record<NonNullable<RoomActiveRound["teaMakerRolloff"]>["pick"], Omit<CardRolloff, "cardName">> = {
  roll: { tiedFor: "highest", stakes: "makes whoever rolls lowest brew" },
  modifier: { tiedFor: "highest modifier", stakes: "makes whoever rolls lowest brew" },
  chooser: { tiedFor: "lowest", stakes: "lets whoever rolls lowest choose who makes tea" },
  number: { tiedFor: "the declared number", stakes: "makes whoever rolls lowest brew" },
  swap_highest: { tiedFor: "highest modifier", stakes: "takes the modifier from whoever rolls lowest" },
  swap_lowest: { tiedFor: "lowest modifier", stakes: "gives the highest modifier to whoever rolls highest" },
  bonus: { tiedFor: "lowest", stakes: "gives the bonus to whoever rolls lowest" },
};

/** What the current Layer's roll-off decides, when a card caused it rather than a tie for who brews. */
export function cardRolloffOf({ swapRolloff, teaMakerRolloff }: RoomActiveRound): CardRolloff | null {
  if (swapRolloff) {
    return swapRolloff.end === "high"
      ? { cardName: swapRolloff.cardName, tiedFor: "highest", stakes: "gives the low roll to whoever rolls lowest" }
      : { cardName: swapRolloff.cardName, tiedFor: "lowest", stakes: "gives the high roll to whoever rolls highest" };
  }
  if (teaMakerRolloff) {
    return { cardName: teaMakerRolloff.cardName, ...PICKS[teaMakerRolloff.pick] };
  }
  return null;
}
