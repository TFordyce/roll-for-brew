import { joinNames } from "@/lib/game/displayName";

// Only rounds resolved before #715 carry these: Last Drip no longer passes over anyone.
export type LastDripPassedOverReason = "absent" | "roll_exempt";

export type LastDripPassedOver = { playerId: string; reason: LastDripPassedOverReason };

export type RawLastDripPassedOver = { player_id: string; reason: LastDripPassedOverReason };

export function parseLastDripPassedOver(raw: RawLastDripPassedOver[] | null | undefined): LastDripPassedOver[] {
  return (raw ?? []).map((p) => ({ playerId: p.player_id, reason: p.reason }));
}

const PASSED_OVER_TEXT: Record<LastDripPassedOverReason, (name: string) => string> = {
  absent: (n) => `${n} isn't in this round`,
  roll_exempt: (n) => `${n} is exempt from rolling`,
};

export function passedOverClause(
  passedOver: LastDripPassedOver[],
  displayName: (playerId: string) => string,
): string {
  return joinNames(
    passedOver.map((p) => PASSED_OVER_TEXT[p.reason](displayName(p.playerId))),
    "",
  );
}
