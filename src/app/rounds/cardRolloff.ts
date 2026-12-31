import type { RoomActiveRound } from "@/lib/room/viewTypes";

export type CardRolloff = { cardName: string; tiedFor: string; stakes: string };

/** What the current Layer's roll-off decides, when a card caused it rather than a tie for who brews. */
export function cardRolloffOf({ swapRolloff, teaMakerRolloff }: RoomActiveRound): CardRolloff | null {
  if (swapRolloff) {
    return swapRolloff.end === "high"
      ? { cardName: swapRolloff.cardName, tiedFor: "highest", stakes: "gives the low roll to whoever rolls lowest" }
      : { cardName: swapRolloff.cardName, tiedFor: "lowest", stakes: "gives the high roll to whoever rolls highest" };
  }
  if (teaMakerRolloff) {
    return {
      cardName: teaMakerRolloff.cardName,
      tiedFor: teaMakerRolloff.pick === "modifier" ? "highest modifier" : "highest",
      stakes: "makes whoever rolls lowest brew",
    };
  }
  return null;
}
