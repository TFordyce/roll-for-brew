"use client";

import type { RoomViewResponse } from "@/lib/api/client";
import type { DrinkType } from "@/lib/api/types";
import { PlayerTile } from "@/app/_components/PlayerTile";

type RosterItem = RoomViewResponse["room"]["roster"][number];

export function RoomRosterGrid({
  roster,
  mode,
  isTestRoom,
  roomId,
  selfPlayerId,
  startedBy,
  orderRoundId,
  orderInitialDrinkType,
  orderPlaced,
}: {
  roster: RosterItem[];
  mode: "open" | "idle";
  isTestRoom: boolean;
  roomId: string;
  selfPlayerId: string;
  startedBy?: string;
  orderRoundId?: string;
  orderInitialDrinkType: DrinkType | null;
  orderPlaced?: boolean;
}) {
  return (
    <div className="grid grid-cols-[repeat(auto-fit,minmax(96px,1fr))] gap-3">
      {roster.map((entry) => (
        <PlayerTile
          key={entry.playerId}
          displayName={entry.displayName}
          email={entry.email}
          avatarUrl={entry.avatarUrl}
          modifier={entry.modifier}
          effectBadges={entry.effectBadges}
          {...(mode === "open"
            ? {
                joined: entry.joined,
                isStarter: entry.playerId === startedBy,
              }
            : {})}
          {...(isTestRoom
            ? mode === "idle"
              ? { isTest: entry.isTest }
              : {}
            : {
                playerId: entry.playerId,
                roomId,
                selfPlayerId,
                orderRoundId,
                orderInitialDrinkType,
                ...(mode === "open" ? { orderPlaced } : {}),
              })}
        />
      ))}
    </div>
  );
}
