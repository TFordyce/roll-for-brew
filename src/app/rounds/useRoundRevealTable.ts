"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { shouldClearRevealHold, type HeldReveal } from "@/app/rounds/revealHold";
import { useDiceReveal, liveDieState } from "@/app/rounds/useDiceReveal";
import type { SharedDie } from "@/app/rounds/DiceTable";
import { computeTableLayout } from "@/lib/game/diceTable";
import { createPlaybackLedger, type PlaybackLedger } from "@/lib/game/revealPlayback";
import { useViewportSize } from "@/lib/hooks/useViewportSize";
import type { LayerRollsRevealedPayload } from "@/lib/supabase/realtime";
import type { RoundParticipant } from "@/lib/api/types";

export type UseRoundRevealTableOptions = {
  activeRoundId: string | null | undefined;
  activeStatus: string | undefined;
  participants: readonly RoundParticipant[];
  selfPlayerId: string;
  holdOwnDieUntilReveal: boolean;
  onRefresh: () => void;
};

/**
 * Orchestrates the reveal-hold state, Dice Table layout, own-die controller,
 * and deduplicated Shared Dice playback for a room's active or held round.
 */
export function useRoundRevealTable({
  activeRoundId,
  activeStatus,
  participants,
  selfPlayerId,
  holdOwnDieUntilReveal,
  onRefresh,
}: UseRoundRevealTableOptions) {
  const [held, setHeld] = useState<HeldReveal | null>(null);
  const holdReveal = useCallback((reveal: HeldReveal) => setHeld(reveal), []);
  const releaseReveal = useCallback(() => {
    setHeld(null);
    onRefresh();
  }, [onRefresh]);

  useEffect(() => {
    if (shouldClearRevealHold(activeRoundId, held?.roundId)) setHeld(null);
  }, [activeRoundId, held]);

  const heldReveal = !activeRoundId ? held : null;
  const showClosed = activeStatus === "closed";
  const revealRoundId = activeRoundId ?? heldReveal?.roundId ?? null;
  const die = useDiceReveal(revealRoundId);

  const viewport = useViewportSize();
  const tableVisible = revealRoundId !== null && (showClosed || heldReveal !== null);
  const tableParticipants = activeRoundId ? participants : (heldReveal?.participants ?? []);
  const tableLayout = computeTableLayout({
    participantIds: tableParticipants.map((p) => p.playerId),
    viewport,
  });

  const selfDie = holdOwnDieUntilReveal ? null : liveDieState(die.state);

  const ledgerRef = useRef<PlaybackLedger | null>(null);
  if (ledgerRef.current === null) ledgerRef.current = createPlaybackLedger();
  const sharedDiceRef = useRef<SharedDie[]>([]);
  const sharedRoundRef = useRef<string | null>(null);
  const [sharedDice, setSharedDice] = useState<SharedDie[]>([]);

  useEffect(() => {
    sharedRoundRef.current = null;
    sharedDiceRef.current = [];
    setSharedDice([]);
  }, [revealRoundId]);

  const recordLayerZeroRolls = useCallback(
    (rolls: LayerRollsRevealedPayload["rolls"]) => {
      if (revealRoundId === null) return;
      if (sharedRoundRef.current !== revealRoundId) {
        sharedRoundRef.current = revealRoundId;
        sharedDiceRef.current = [];
      }
      const controllerOwnsSelf = !holdOwnDieUntilReveal && die.state.phase !== "idle";
      let changed = false;
      for (const roll of rolls) {
        if (sharedDiceRef.current.some((d) => d.playerId === roll.playerId)) continue;
        if (roll.playerId === selfPlayerId && controllerOwnsSelf) continue;
        const play = ledgerRef.current!.claim({
          roundId: revealRoundId,
          layer: 0,
          playerId: roll.playerId,
        });
        sharedDiceRef.current = [
          ...sharedDiceRef.current,
          {
            playerId: roll.playerId,
            value: roll.value,
            discardedValue: roll.discardedValue,
            owesThrow: play,
          },
        ];
        changed = true;
      }
      if (changed) setSharedDice(sharedDiceRef.current);
    },
    [revealRoundId, selfPlayerId, holdOwnDieUntilReveal, die.state.phase],
  );

  const dismissSelfDie = useCallback(() => {
    die.dismiss();
    sharedDiceRef.current = sharedDiceRef.current.filter((d) => d.playerId !== selfPlayerId);
    setSharedDice([...sharedDiceRef.current]);
  }, [die.dismiss, selfPlayerId]);

  return {
    heldReveal,
    holdReveal,
    releaseReveal,
    revealRoundId,
    die,
    tableVisible,
    tableLayout,
    selfDie,
    sharedDice,
    recordLayerZeroRolls,
    dismissSelfDie,
  };
}
