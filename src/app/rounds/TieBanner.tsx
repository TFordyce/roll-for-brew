"use client";

import { useRoomView } from "@/lib/room/RoomViewProvider";
import type { RollInputMode } from "@/lib/api/types";
import type { RoomTiedParticipant } from "@/lib/room/viewTypes";
import { firstNameOrFallback, joinNames } from "@/lib/game/displayName";
import { cardRolloffOf } from "@/app/rounds/cardRolloff";
import { TieRollBar } from "@/app/rounds/TieRollBar";

export type TiedParticipant = Omit<RoomTiedParticipant, "hasRolled">;

export function TieBanner({
  roundId,
  tiedParticipants,
  selfPlayerId,
  ownRoll,
  rollInputMode,
}: {
  roundId: string;
  tiedParticipants: TiedParticipant[];
  selfPlayerId: string;
  ownRoll: number | null;
  rollInputMode: RollInputMode | null;
}) {
  const view = useRoomView();
  const active = view.room.activeRound;
  if (!active || active.roundId !== roundId || !view.viewer.panels.tieBanner) return null;

  const rolloff = cardRolloffOf(active);
  const activeTied = tiedParticipants.filter((p) => !p.excludedAt);
  const isTied = activeTied.some((p) => p.playerId === selfPlayerId);
  const tiedNames = activeTied.map((p) => firstNameOrFallback(p.displayName, p.email));
  const otherTiedNames = activeTied
    .filter((p) => p.playerId !== selfPlayerId)
    .map((p) => firstNameOrFallback(p.displayName, p.email));

  return (
    <>
      <p className="mb-2 text-center font-body text-sm text-parchment-dim">
        {joinNames(tiedNames, "Someone")} tied
        {rolloff
          ? ` for ${rolloff.tiedFor} — rolling off for ${rolloff.cardName}…`
          : " — rerolling…"}
      </p>

      {isTied ? (
        <TieRollBar
          roundId={roundId}
          ownRoll={ownRoll}
          rollInputMode={rollInputMode}
          otherTiedNames={otherTiedNames}
          rolloff={rolloff}
        />
      ) : null}
    </>
  );
}
