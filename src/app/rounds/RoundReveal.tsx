"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { useRoomAnimationEvents, useRoomRefresh, useRoomView } from "@/lib/room/RoomViewProvider";
import { browserApi } from "@/lib/api/browser";
import { type LayerRollsRevealedPayload, type RoundRevealedPayload } from "@/lib/supabase/realtime";
import { firstNameOrFallback } from "@/lib/game/displayName";
import { getRoundRecap, type RoundRecapData } from "@/lib/api/roundRecap";
import { resolveLayer } from "@/lib/game/resolveLayer";
import { buildRerollChain, buildRoundRecap } from "@/lib/game/roundRecap";
import { type HeldReveal } from "@/app/rounds/revealHold";
import { type DiceRevealController } from "@/app/rounds/useDiceReveal";
import { CardFrame } from "@/app/_components/CardFrame";
import { RollRowExpression } from "@/app/_components/RollRowExpression";
import { DieIcon } from "@/app/_components/DieIcon";
import { ModifierBreakdown } from "@/app/_components/ModifierBreakdown";
import { RoundRecap, scrollToRecapPlayer } from "@/app/_components/RoundRecap";
import { RerollChainRows } from "@/app/_components/RerollChainRows";
import { ScrappedGenerationDisclosure } from "@/app/_components/ScrappedGenerationDisclosure";

export type RoundRevealParticipant = {
  playerId: string;
  displayName: string | null;
  email: string;
  modifier: number;
};

const RESULTS_TIMEOUT_MS = 5 * 60 * 1000;

function uniqueLowest<T extends { playerId: string }>(
  items: readonly T[],
  score: (item: T) => number,
): string | null {
  if (items.length === 0) return null;
  const min = Math.min(...items.map(score));
  const lowest = items.filter((item) => score(item) === min);
  return lowest.length === 1 ? lowest[0]!.playerId : null;
}

/**
 * Fallback Tea Maker derivation from a resolved Recap when neither RoomView
 * history (empty in the Test Room) nor a live round-revealed broadcast is present.
 */
export function deriveBrewerIdFromRecap(recap: RoundRecapData): string | null {
  if (!recap.resolved || recap.provisional) return null;

  const tieLayers = recap.layers.filter((l) => l.layer > 0 && l.rolls.length > 0);
  if (tieLayers.length > 0) {
    const finalLayer = tieLayers.reduce((highest, current) =>
      current.layer > highest.layer ? current : highest,
    );
    const result = resolveLayer(
      finalLayer.rolls.map((r) => ({
        playerId: r.playerId,
        roll: r.value,
        modifier: r.modifierSnapshot,
      })),
    );
    return result.outcome === "brewer" ? result.playerId : null;
  }

  const appliedSteps = recap.trace.filter((s) => !s.negated && s.outcome === "applied");

  const brewDebt = appliedSteps.find(
    (s) => s.detail.kind === "brew_debt" && s.after.value !== "owes" && s.targetPlayer !== null,
  );
  if (brewDebt?.targetPlayer) return brewDebt.targetPlayer;

  const declaredNumber = appliedSteps.find(
    (s) => s.detail.kind === "declared_number_tea_maker" && s.targetPlayer !== null,
  );
  if (declaredNumber?.targetPlayer) return declaredNumber.targetPlayer;

  const overrides = appliedSteps.filter(
    (s) =>
      s.detail.kind === "tea_maker_override" &&
      s.detail.overrideReason === null &&
      s.targetPlayer !== null,
  );
  const lastOverride = overrides[overrides.length - 1];
  if (lastOverride?.targetPlayer) return lastOverride.targetPlayer;

  if (!recap.summary || recap.summary.length === 0) return null;

  const allImmune = appliedSteps.some(
    (s) => s.detail.kind === "brewer_immunity" && s.detail.tier === "all_immune",
  );
  const immuneLowestRollers = new Set(
    appliedSteps
      .filter(
        (s) =>
          s.detail.kind === "brewer_immunity" &&
          s.detail.tier === "lowest_roller" &&
          s.targetPlayer !== null,
      )
      .map((s) => s.targetPlayer!),
  );
  const candidates = allImmune
    ? recap.summary
    : recap.summary.filter((entry) => !immuneLowestRollers.has(entry.playerId));
  if (candidates.length === 0) return null;

  const nat1s = candidates.filter((e) => e.nat === "nat1");
  if (nat1s.length > 0) return uniqueLowest(nat1s, (e) => e.composed);

  const nonNat20 = candidates.filter((e) => e.nat !== "nat20");
  if (nonNat20.length > 0) return uniqueLowest(nonNat20, (e) => e.total);

  return uniqueLowest(candidates, (e) => e.composed);
}

export function RoundReveal({
  roomId,
  roundId,
  participants,
  selfPlayerId,
  ownRoll,
  ownDiscardedRoll = null,
  die,
  onLayerZeroRolls,
  onRevealed,
  onResultsDone,
}: {
  roomId: string;
  roundId: string;
  participants: RoundRevealParticipant[];
  selfPlayerId: string;
  ownRoll: number | null;
  ownDiscardedRoll?: number | null;
  die: DiceRevealController;
  /** Every layer-0 roll the moment it is revealed, for the dice table. */
  onLayerZeroRolls?: (rolls: LayerRollsRevealedPayload["rolls"]) => void;
  onRevealed?: (reveal: HeldReveal) => void;
  onResultsDone?: () => void;
}) {
  const view = useRoomView();
  const refresh = useRoomRefresh();
  const [broadcastRolls, setBroadcastRolls] = useState<LayerRollsRevealedPayload["rolls"] | null>(null);
  const [broadcastBrewerId, setBroadcastBrewerId] = useState<string | null>(null);
  const [showKettleModal, setShowKettleModal] = useState(false);
  const [recap, setRecap] = useState<RoundRecapData | null>(null);
  const resultsTimeoutRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const kettleShownRef = useRef<string | null>(null);

  const clearResultsTimeout = useCallback(() => {
    if (resultsTimeoutRef.current !== null) {
      clearTimeout(resultsTimeoutRef.current);
      resultsTimeoutRef.current = null;
    }
  }, []);

  function startResultsTimeout() {
    clearResultsTimeout();
    resultsTimeoutRef.current = setTimeout(() => (onResultsDone ?? refresh)(), RESULTS_TIMEOUT_MS);
  }

  useEffect(() => {
    setBroadcastRolls(null);
    setBroadcastBrewerId(null);
    setShowKettleModal(false);
    setRecap(null);
    kettleShownRef.current = null;
    clearResultsTimeout();
    return clearResultsTimeout;
  }, [roomId, roundId, clearResultsTimeout]);

  useEffect(() => {
    let cancelled = false;
    getRoundRecap(browserApi(), roundId)
      .then((data) => {
        if (!cancelled) setRecap(data);
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, [roundId, view.version]);

  function handleLayerZeroRolls(revealedRolls: LayerRollsRevealedPayload["rolls"]) {
    setBroadcastRolls(revealedRolls);
    onLayerZeroRolls?.(revealedRolls);
    const ownRollRevealed = revealedRolls.find((r) => r.playerId === selfPlayerId);
    if (ownRollRevealed) die.rollResolved(ownRollRevealed.value, ownRollRevealed.discardedValue);
  }

  useRoomAnimationEvents(roundId, {
    "layer-rolls-revealed": (payload) => {
      if (payload.layer === 0) handleLayerZeroRolls(payload.rolls);
    },
    "round-revealed": (payload: RoundRevealedPayload) => {
      if (payload.layer === 0) handleLayerZeroRolls(payload.rolls);
      setBroadcastBrewerId(payload.brewerId);
      onRevealed?.({ roundId, participants });
      if (payload.brewerId === selfPlayerId && kettleShownRef.current !== roundId) {
        kettleShownRef.current = roundId;
        setShowKettleModal(true);
      }
      startResultsTimeout();
    },
  });

  function dismissKettleModal() {
    setShowKettleModal(false);
    startResultsTimeout();
  }

  const recapLayerZeroRolls = recap?.layers.find((l) => l.layer === 0)?.rolls;
  const effectiveRolls =
    recapLayerZeroRolls && recapLayerZeroRolls.length > 0 ? recapLayerZeroRolls : broadcastRolls;
  const historyBrewerId = view.room.history.find((h) => h.roundId === roundId)?.brewerId ?? null;
  const effectiveBrewerId =
    historyBrewerId ?? broadcastBrewerId ?? (recap ? deriveBrewerIdFromRecap(recap) : null);

  const revealedValueByPlayerId = new Map(effectiveRolls?.map((r) => [r.playerId, r.value]) ?? []);
  const discardedValueByPlayerId = new Map(effectiveRolls?.map((r) => [r.playerId, r.discardedValue]) ?? []);
  const enteredByAdminByPlayerId = new Map(effectiveRolls?.map((r) => [r.playerId, r.enteredByAdmin]) ?? []);
  const brewer = participants.find((p) => p.playerId === effectiveBrewerId);
  const firstNameByPlayerId = new Map(
    participants.map((p) => [p.playerId, firstNameOrFallback(p.displayName, p.email)]),
  );

  const recapDisplayName = (playerId: string) => firstNameByPlayerId.get(playerId) ?? playerId;
  const recapModel = recap
    ? buildRoundRecap({
        data: recap,
        displayName: recapDisplayName,
      })
    : null;
  const hasRecap = recapModel?.hasContent ?? false;
  const provisional = recapModel?.provisional ?? false;
  const ownResolverRow = recapModel?.rows.find((r) => r.playerId === selfPlayerId) ?? null;

  // Land the die as soon as the roller's own value reaches this client, not at
  // the round-wide reveal (owner feedback on #600: the tumble was hiding a
  // number the roller already had). The broadcast resolve below stays as a
  // harmless confirmation; the machine follows it if the values ever diverge.
  useEffect(() => {
    if (ownRoll !== null) die.rollResolved(ownRoll, ownDiscardedRoll);
  }, [ownRoll, ownDiscardedRoll, die.rollResolved]);

  useEffect(() => {
    if (ownResolverRow) die.resolverOutputArrived(ownResolverRow.roll);
  }, [ownResolverRow?.roll, die.resolverOutputArrived]);

  const scrappedGenerations = recap?.scrappedGenerations ?? [];

  return (
    <>
      {showKettleModal && brewer ? (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/70 p-4">
          <div className="rounded-lg border-4 border-gilt bg-tavern-panel p-6 text-center shadow-[0_0_0_1px_theme(colors.gilt.dark),0_8px_24px_rgb(0_0_0_/_0.5)]">
            <p className="font-display text-xl font-semibold uppercase tracking-widest text-gilt-bright">
              Get the kettle on, {brewer.displayName ?? brewer.email}
            </p>
            <button
              type="button"
              onClick={dismissKettleModal}
              className="mt-5 w-full rounded-md border-2 border-gilt bg-ember px-4 py-2 font-display text-sm uppercase tracking-widest text-parchment hover:bg-ember-bright"
            >
              Show results
            </button>
          </div>
        </div>
      ) : null}

      {scrappedGenerations.length > 0 ? (
        <ScrappedGenerationDisclosure
          generations={scrappedGenerations}
          roster={participants.map((p) => p.playerId)}
          displayName={recapDisplayName}
        />
      ) : null}

      {hasRecap && recapModel ? <RoundRecap model={recapModel} /> : null}

      <CardFrame title="Rolling">
        {provisional ? (
          <p className="mb-2 font-body text-[11px] italic text-parchment-dim">so far — reactions pending</p>
        ) : null}
        <ul className="divide-y divide-gilt-dark/40">
          {participants.map((p) => {
            const revealedValue = revealedValueByPlayerId.get(p.playerId);
            const value = revealedValue ?? (p.playerId === selfPlayerId ? ownRoll : null);
            const discardedValue =
              discardedValueByPlayerId.get(p.playerId) ??
              (p.playerId === selfPlayerId ? ownDiscardedRoll : null);
            const enteredByAdmin = enteredByAdminByPlayerId.get(p.playerId) ?? false;
            const isBrewer = effectiveBrewerId === p.playerId && !provisional;
            const rerollChain = recap
              ? buildRerollChain(p.playerId, recap.layers, recap.layerParticipants)
              : [];
            const resolverRow = recapModel?.rows.find((r) => r.playerId === p.playerId) ?? null;
            const shownBadge = resolverRow ? (resolverRow.badgeValue ?? "—") : "?";

            return (
              <li key={p.playerId} className="py-2">
                <div className="flex items-center justify-between gap-3">
                  <ModifierBreakdown playerId={p.playerId} roomId={roomId} modifier={p.modifier} />
                  <div
                    className={`flex min-w-0 flex-1 flex-col gap-y-0.5 sm:flex-row sm:items-center sm:gap-x-2 ${
                      hasRecap ? "cursor-pointer" : ""
                    }`}
                    onClick={hasRecap ? () => scrollToRecapPlayer(p.playerId) : undefined}
                    title={hasRecap ? "Jump to this player's Recap steps" : undefined}
                  >
                    <span className="font-body text-sm text-parchment" title={p.displayName ?? p.email}>
                      {firstNameOrFallback(p.displayName, p.email)}
                    </span>
                    {enteredByAdmin ? (
                      <span
                        className="w-fit rounded-sm border border-gilt-dark px-1 font-display text-[9px] uppercase tracking-widest text-parchment-dim"
                        title="Entered by an admin on this player's behalf"
                      >
                        Proxy
                      </span>
                    ) : null}
                    {resolverRow ? (
                      <RollRowExpression row={resolverRow} />
                    ) : value !== null ? (
                      // A fixed 36px slot, so swapping in a value never moves
                      // the row. The value lives here, not on the die: the
                      // table's die is the flourish, this is the readable
                      // record (and what assistive tech gets).
                      <span className="flex h-9 items-center gap-1 font-mono text-sm text-parchment-dim">
                        <DieIcon shape="d20" value={value} className="h-5 w-5" />
                        {discardedValue !== null ? (
                          <span className="text-parchment-dim/60 line-through">{discardedValue}</span>
                        ) : null}
                      </span>
                    ) : null}
                  </div>
                  <span
                    className={`flex h-9 w-9 items-center justify-center rounded-md border-2 font-display text-sm ${
                      value === null && !resolverRow
                        ? "animate-spin border-gilt-dark text-parchment-dim"
                        : isBrewer
                          ? "border-gilt-bright bg-ember text-parchment shadow-[0_0_10px_theme(colors.gilt.DEFAULT)]"
                          : "border-gilt bg-tavern-panel-dark text-parchment"
                    }`}
                  >
                    {shownBadge}
                  </span>
                </div>

                <RerollChainRows chain={rerollChain} />
              </li>
            );
          })}
        </ul>
      </CardFrame>
    </>
  );
}
