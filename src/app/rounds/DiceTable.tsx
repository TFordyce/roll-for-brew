"use client";

import { useEffect, useState } from "react";
import {
  type DiceTableLayout,
  type DiceTableSlot,
  discardedSlotFor,
  discardedTableObstacles,
  tableObstacles,
} from "@/lib/game/diceTable";
import { deriveThrowTrack } from "@/lib/game/diceSeeds";
import type { DiceObstacle } from "@/lib/game/dicePhysics";
import { useReducedMotion } from "@/lib/hooks/useReducedMotion";
import { type LiveDieState } from "./useDiceReveal";
import { AnimatedDie } from "./AnimatedDie";
import { DIE_SIZE_PX, DieFaces } from "./DieFaces";

// One revealed layer-0 roll, as this client should show it.
export type SharedDie = {
  readonly playerId: string;
  readonly value: number;
  readonly discardedValue?: number | null;
  /** True while this client still owes the throw; false once it has played. */
  readonly owesThrow: boolean;
};

// The round's dice, resting on the pixel-art scene's plank.
//
// Every revealed layer-0 roll gets the same derived throw on every client
// (#607) — the roller's own die is simply the one that may also land early —
// and each throw is played against the round's other dice (#613). The table is
// pointer-transparent so it never blocks the room, and only the viewer's own
// die takes clicks.
export function DiceTable({
  layout,
  roundId,
  selfPlayerId,
  selfDie,
  sharedDice,
  onDismiss,
}: {
  layout: DiceTableLayout;
  roundId: string;
  selfPlayerId: string;
  /** The viewer's own die, when it is landing early rather than with the reveal. */
  selfDie: LiveDieState | null;
  sharedDice: readonly SharedDie[];
  onDismiss: () => void;
}) {
  const reducedMotion = useReducedMotion();
  const slotByPlayerId = new Map(layout.slots.map((slot) => [slot.playerId, slot]));

  const selfSlot = selfDie ? slotByPlayerId.get(selfPlayerId) : undefined;
  const selfTrack =
    selfDie && selfSlot
      ? deriveThrowTrack(roundId, 0, selfPlayerId, tableObstacles(layout, selfPlayerId))
      : null;

  const selfDiscardedValue =
    selfDie && selfDie.phase === "landed" && selfDie.discardedValue !== undefined
      ? selfDie.discardedValue
      : null;
  const selfDiscardedSlot =
    selfDiscardedValue !== null ? discardedSlotFor(layout, selfPlayerId) : null;
  const selfDiscardedTrack =
    selfDiscardedValue !== null && selfDiscardedSlot
      ? deriveThrowTrack(roundId, 0, selfPlayerId, discardedTableObstacles(layout, selfPlayerId), 1)
      : null;

  const shared = sharedDice
    .filter((die) => !(selfDie && die.playerId === selfPlayerId))
    .map((die) => ({ die, slot: slotByPlayerId.get(die.playerId) }))
    .filter((entry): entry is { die: SharedDie; slot: DiceTableSlot } => entry.slot !== undefined);

  if (!selfSlot && shared.length === 0) return null;

  return (
    <div className="pointer-events-none fixed inset-0 z-10 overflow-hidden">
      {shared.map(({ die, slot }) => {
        // A manual or proxy roll never starts the viewer's controller, so the
        // viewer's own die arrives through the shared batch — it must still be
        // the one die that can be dismissed.
        const isSelf = die.playerId === selfPlayerId;
        const discSlot =
          die.discardedValue != null ? discardedSlotFor(layout, die.playerId) : null;
        return (
          <div key={die.playerId}>
            {die.discardedValue != null && discSlot ? (
              <Slot x={discSlot.x} y={discSlot.y} dieSizePx={discSlot.dieSizePx}>
                {die.owesThrow && !reducedMotion ? (
                  <SharedDiePlayback
                    roundId={roundId}
                    playerId={die.playerId}
                    value={die.discardedValue}
                    obstacles={discardedTableObstacles(layout, die.playerId)}
                    dieIndex={1}
                    muted
                    interactive={isSelf}
                    onDismiss={isSelf ? onDismiss : undefined}
                  />
                ) : (
                  <SettledDie value={die.discardedValue} muted />
                )}
              </Slot>
            ) : null}

            <Slot x={slot.x} y={slot.y} dieSizePx={layout.dieSizePx}>
              {die.owesThrow && !reducedMotion ? (
                <SharedDiePlayback
                  roundId={roundId}
                  playerId={die.playerId}
                  value={die.value}
                  obstacles={tableObstacles(layout, die.playerId)}
                  interactive={isSelf}
                  onDismiss={isSelf ? onDismiss : undefined}
                />
              ) : (
                <SettledDie value={die.value} />
              )}
            </Slot>
          </div>
        );
      })}

      {selfDiscardedSlot && selfDiscardedTrack && selfDie && selfDie.phase === "landed" && selfDiscardedValue !== null ? (
        <Slot
          x={selfDiscardedSlot.x}
          y={selfDiscardedSlot.y}
          dieSizePx={selfDiscardedSlot.dieSizePx}
        >
          <span className="pointer-events-auto block">
            <AnimatedDie
              state={{ phase: "landed", value: selfDiscardedValue, entrance: selfDie.entrance }}
              track={selfDiscardedTrack}
              onDismiss={onDismiss}
              muted
              fullFlightOnMount
            />
          </span>
        </Slot>
      ) : null}

      {selfSlot && selfDie && selfTrack ? (
        <Slot x={selfSlot.x} y={selfSlot.y} dieSizePx={layout.dieSizePx}>
          <span className="pointer-events-auto block">
            <AnimatedDie state={selfDie} track={selfTrack} onDismiss={onDismiss} />
          </span>
        </Slot>
      ) : null}
    </div>
  );
}

function Slot({
  x,
  y,
  dieSizePx,
  children,
}: {
  x: number;
  y: number;
  dieSizePx: number;
  children: React.ReactNode;
}) {
  const scale = dieSizePx / DIE_SIZE_PX;

  return (
    <div
      className="absolute"
      style={{
        left: x - dieSizePx / 2,
        top: y - dieSizePx / 2,
        width: dieSizePx,
        height: dieSizePx,
      }}
    >
      <span
        className="block origin-top-left"
        style={{
          width: DIE_SIZE_PX,
          height: DIE_SIZE_PX,
          transform: `scale(${scale})`,
        }}
      >
        {children}
      </span>
    </div>
  );
}

// A die that owes the viewer its throw: it mounts with the whole batch, plays
// its derived track against the table's other dice, then settles onto the
// value. Reduced-motion clients never get here — they render a settled face.
function SharedDiePlayback({
  roundId,
  playerId,
  value,
  obstacles,
  dieIndex = 0,
  muted = false,
  interactive,
  onDismiss,
}: {
  roundId: string;
  playerId: string;
  value: number;
  obstacles: readonly DiceObstacle[];
  dieIndex?: number;
  muted?: boolean;
  interactive: boolean;
  onDismiss?: () => void;
}) {
  const track = deriveThrowTrack(roundId, 0, playerId, obstacles, dieIndex);
  const [landed, setLanded] = useState(false);

  useEffect(() => {
    const timer = setTimeout(() => setLanded(true), track.durationMs);
    return () => clearTimeout(timer);
  }, [track]);

  return (
    <AnimatedDie
      state={landed ? { phase: "landed", value, entrance: "landing" } : { phase: "rolling" }}
      track={track}
      muted={muted}
      interactive={interactive}
      onDismiss={onDismiss}
    />
  );
}

function SettledDie({ value, muted = false }: { value: number; muted?: boolean }) {
  return (
    <span
      aria-hidden="true"
      className={`relative block [perspective:220px] ${muted ? "opacity-70" : ""}`}
      style={{ width: DIE_SIZE_PX, height: DIE_SIZE_PX }}
    >
      <span className="absolute inset-0 block [transform-style:preserve-3d]">
        <DieFaces value={value} muted={muted} />
      </span>
    </span>
  );
}
