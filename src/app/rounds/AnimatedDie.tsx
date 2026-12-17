"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { useReducedMotion } from "@/lib/hooks/useReducedMotion";
import {
  SETTLE_TAIL_MS,
  flightWaapiKeyframes,
  settleWaapiKeyframes,
  type DiceFlightTrack,
} from "@/lib/game/dicePhysics";
import type { LiveDieState } from "./useDiceReveal";
import { DIE_SIZE_PX, DieFaces } from "./DieFaces";

// When the die mounts already landed (remount into a landed machine state) the
// flight replays from this far into the track: a short drop-and-bounce entry.
const MOUNTED_LANDED_MS = 500;

// Drop keyframes that start after fromMs, renormalised to a 0..1 timeline.
function sliceKeyframes(
  keyframes: { offset: number; transform: string }[],
  durationMs: number,
  fromMs: number,
): { offset: number; transform: string }[] {
  if (fromMs <= 0) return keyframes;
  const start = fromMs / durationMs;
  return keyframes
    .filter((k) => k.offset >= start)
    .map((k) => ({ offset: (k.offset - start) / (1 - start), transform: k.transform }));
}

// Plays one die's throw track. The track is handed in rather than generated
// here, so the roller's early die and every other client's shared die can be
// driven by the very same samples — which is what makes their rests agree.
export function AnimatedDie({
  state,
  track,
  onDismiss,
  interactive = true,
  muted = false,
  fullFlightOnMount = false,
}: {
  state: LiveDieState;
  track: DiceFlightTrack;
  onDismiss?: () => void;
  interactive?: boolean;
  /** Visually dims the die once settled (used for the discarded advantage/disadvantage die). */
  muted?: boolean;
  /** Play the full throw from 0ms even if mounted already in the landed state. */
  fullFlightOnMount?: boolean;
}) {
  const reducedMotion = useReducedMotion();
  const spinRef = useRef<HTMLSpanElement | null>(null);
  const flightRef = useRef<Animation | null>(null);
  const settleRef = useRef<Animation | null>(null);
  const trackRef = useRef<DiceFlightTrack | null>(null);
  const pendingValueRef = useRef<number | undefined>(undefined);
  const settledRef = useRef(false);
  const [revealedValue, setRevealedValue] = useState<number | undefined>(undefined);

  const startSettle = useCallback((settled: number) => {
    if (settledRef.current) {
      setRevealedValue(settled);
      return;
    }
    settledRef.current = true;
    flightRef.current?.cancel();
    flightRef.current = null;
    // the value rides the face through the settle snap: the reveal moment
    setRevealedValue(settled);
    const el = spinRef.current;
    const currentTrack = trackRef.current;
    if (!el || !currentTrack) return;
    settleRef.current = el.animate(settleWaapiKeyframes(currentTrack), {
      duration: SETTLE_TAIL_MS,
      fill: "both",
    });
  }, []);

  // Flight playback runs once per mount; reduced-motion users get today's
  // static appear instead. The matchMedia read here (not the hook's state)
  // because the hook resolves a tick after mount and must not start motion.
  useEffect(() => {
    const el = spinRef.current;
    if (!el || window.matchMedia("(prefers-reduced-motion: reduce)").matches) return;
    trackRef.current = track;
    const keyframes = flightWaapiKeyframes(track);
    // keep at least half the flight so a tiny track can never slice to nothing
    const fromMs =
      state.phase === "landed" && !fullFlightOnMount
        ? Math.min(MOUNTED_LANDED_MS, track.durationMs / 2)
        : 0;
    const flight = el.animate(sliceKeyframes(keyframes, track.durationMs, fromMs), {
      duration: track.durationMs - fromMs,
      easing: "linear",
      fill: "both",
    });
    flight.onfinish = () => {
      const pending = pendingValueRef.current;
      if (pending !== undefined) startSettle(pending);
    };
    flightRef.current = flight;
    return () => {
      flight.cancel();
      settleRef.current?.cancel();
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps -- playback is per-mount; later machine transitions only deliver the value
  }, []);

  // Honour a reduced-motion preference that arrives mid-choreography: cut the
  // playback and leave the die where it is, revealing the value if landed.
  // Idempotent under re-runs (late value deliveries land the same way).
  useEffect(() => {
    if (!reducedMotion) return;
    flightRef.current?.cancel();
    flightRef.current = null;
    settleRef.current?.cancel();
    settledRef.current = true;
    if (state.phase === "landed") setRevealedValue(state.value);
  }, [reducedMotion, state]);

  // The machine's resolve: the value is known, but the face waits for the
  // settle moment. A landed correction after settle just swaps the number.
  useEffect(() => {
    if (state.phase !== "landed") return;
    if (state.entrance === "static" || settledRef.current) {
      startSettle(state.value);
      return;
    }
    pendingValueRef.current = state.value;
    const flight = flightRef.current;
    if (flight === null || flight.playState === "finished") startSettle(state.value);
  }, [state, startSettle]);

  const landed = state.phase === "landed";
  const showMuted = muted && revealedValue !== undefined;
  const face = (
    <span
      ref={spinRef}
      className={`absolute inset-0 block [transform-style:preserve-3d] transition-opacity duration-300 ${
        showMuted ? "opacity-70" : ""
      }`}
    >
      <DieFaces value={revealedValue} muted={showMuted} />
    </span>
  );

  if (!interactive) {
    return (
      <span
        aria-hidden="true"
        className="relative block shrink-0 [perspective:220px]"
        style={{ width: DIE_SIZE_PX, height: DIE_SIZE_PX }}
      >
        {face}
      </span>
    );
  }

  return (
    <button
      type="button"
      onClick={(event) => {
        event.stopPropagation();
        if (landed) onDismiss?.();
      }}
      disabled={!landed}
      aria-hidden={landed ? undefined : true}
      aria-label={landed ? "Back to the roll row" : undefined}
      title={landed ? "Back to the roll row" : undefined}
      className={`relative block shrink-0 [perspective:220px] ${landed ? "cursor-pointer" : "cursor-default"}`}
      style={{ width: DIE_SIZE_PX, height: DIE_SIZE_PX }}
    >
      {face}
    </button>
  );
}
