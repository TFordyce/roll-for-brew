"use client";

import { useEffect, useMemo, useState } from "react";
import { createClient } from "@/lib/supabase/client";
import type { RoomView } from "@/lib/room/roomViewStore";
import { getInDeckSpellCards, type InDeckSpellCard } from "@/lib/supabase/spellCards";
import { RollForOthers, type PendingRoller } from "@/app/admin/test-room/RollForOthers";

type PendingRollersView = {
  room: {
    activeRound: {
      expectedRollerIds: readonly string[];
      rolledPlayerIds: readonly string[];
    } | null;
    namesByPlayerId: Readonly<Record<string, string>>;
  };
  viewer: { playerId: string };
};

export function pendingOtherRollers({ room, viewer }: PendingRollersView): PendingRoller[] {
  const active = room.activeRound;
  if (!active) return [];
  const rolledIds = new Set(active.rolledPlayerIds);
  return active.expectedRollerIds
    .filter((id) => id !== viewer.playerId && !rolledIds.has(id))
    .map((id) => ({
      playerId: id,
      name: room.namesByPlayerId[id] ?? id,
    }));
}

export function LiveRollForOthers({ view }: { view: RoomView }) {
  const { room } = view;
  const roundId = room.activeRound?.roundId ?? null;
  const pendingRollers = useMemo(() => pendingOtherRollers(view), [view]);
  const hasPending = pendingRollers.length > 0;
  const [inDeckCards, setInDeckCards] = useState<InDeckSpellCard[]>([]);

  useEffect(() => {
    if (!hasPending) {
      setInDeckCards([]);
      return;
    }
    let cancelled = false;
    const supabase = createClient();
    getInDeckSpellCards(supabase, room.roomId)
      .then((cards) => {
        if (!cancelled) setInDeckCards(cards);
      })
      .catch((error) => console.error("roll-for-others refresh failed", error));
    return () => {
      cancelled = true;
    };
  }, [hasPending, room.roomId, view.version]);

  if (!roundId) return null;
  return <RollForOthers roundId={roundId} pendingRollers={pendingRollers} inDeckCards={inDeckCards} />;
}
