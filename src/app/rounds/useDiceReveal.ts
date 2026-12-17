"use client";

import { useEffect, useMemo, useRef, useState } from "react";
import { useReducedMotion } from "@/lib/hooks/useReducedMotion";

export type DiceRevealEntrance = "landing" | "static";

export type DiceRevealState =
  | { phase: "idle" }
  | { phase: "rolling" }
  | { phase: "landed"; value: number; discardedValue?: number; entrance: DiceRevealEntrance }
  | { phase: "dismissed" };

export type DiceRevealEvent =
  | { type: "rollSubmitted" }
  | { type: "rollResolved"; value: number; discardedValue?: number | null }
  | { type: "resolverOutputArrived"; value: number }
  | { type: "dismiss" };

export const initialDiceRevealState: DiceRevealState = { phase: "idle" };

// The phases where a die is on screen. Shared by the die components, the table
// and the room screen so they all agree on when a die exists.
export type LiveDieState = Extract<DiceRevealState, { phase: "rolling" | "landed" }>;

export function liveDieState(state: DiceRevealState): LiveDieState | null {
  return state.phase === "rolling" || state.phase === "landed" ? state : null;
}

export function transitionDiceReveal(
  state: DiceRevealState,
  event: DiceRevealEvent,
  reducedMotion: boolean,
): DiceRevealState {
  if (event.type === "dismiss") {
    return state.phase === "landed" ? { phase: "dismissed" } : state;
  }
  if (event.type === "rollSubmitted") {
    return state.phase === "idle" ? { phase: "rolling" } : state;
  }
  if (event.type === "rollResolved") {
    const discarded = event.discardedValue ?? null;
    if (state.phase === "rolling") {
      const entrance: DiceRevealEntrance = reducedMotion ? "static" : "landing";
      return discarded !== null
        ? { phase: "landed", value: event.value, discardedValue: discarded, entrance }
        : { phase: "landed", value: event.value, entrance };
    }
    if (state.phase === "landed") {
      const nextDiscarded = discarded ?? state.discardedValue ?? null;
      const curDiscarded = state.discardedValue ?? null;
      if (state.value !== event.value || curDiscarded !== nextDiscarded) {
        return nextDiscarded !== null
          ? { phase: "landed", value: event.value, discardedValue: nextDiscarded, entrance: state.entrance }
          : { phase: "landed", value: event.value, entrance: state.entrance };
      }
    }
    return state;
  }
  if (event.type === "resolverOutputArrived") {
    if (state.phase === "landed" && state.value !== event.value) {
      return { phase: "dismissed" };
    }
    return state;
  }
  return state;
}

export type DiceRevealInputs = {
  rollSubmitted: () => void;
  rollResolved: (value: number, discardedValue?: number | null) => void;
  resolverOutputArrived: (value: number) => void;
  dismiss: () => void;
};

export type DiceRevealController = DiceRevealInputs & { state: DiceRevealState };

export function createDiceRevealController(options: {
  onStateChange: (state: DiceRevealState) => void;
  getReducedMotion: () => boolean;
}): DiceRevealInputs & { getState: () => DiceRevealState; reset: () => void } {
  let state = initialDiceRevealState;
  const adopt = (next: DiceRevealState) => {
    if (next === state) return;
    state = next;
    options.onStateChange(state);
  };
  const dispatch = (event: DiceRevealEvent) => {
    adopt(transitionDiceReveal(state, event, options.getReducedMotion()));
  };
  return {
    getState: () => state,
    reset: () => adopt(initialDiceRevealState),
    rollSubmitted: () => dispatch({ type: "rollSubmitted" }),
    rollResolved: (value: number, discardedValue?: number | null) =>
      dispatch({ type: "rollResolved", value, discardedValue }),
    resolverOutputArrived: (value: number) => dispatch({ type: "resolverOutputArrived", value }),
    dismiss: () => dispatch({ type: "dismiss" }),
  };
}

export function useDiceReveal(roundId: string | null): DiceRevealController {
  const [state, setState] = useState<DiceRevealState>(initialDiceRevealState);
  const reducedMotion = useReducedMotion();
  const reducedMotionRef = useRef(reducedMotion);

  useEffect(() => {
    reducedMotionRef.current = reducedMotion;
  }, [reducedMotion]);

  const [controller] = useState(() =>
    createDiceRevealController({
      onStateChange: setState,
      getReducedMotion: () => reducedMotionRef.current,
    }),
  );

  useEffect(() => {
    controller.reset();
  }, [roundId, controller]);

  return useMemo(
    () => ({
      state,
      rollSubmitted: controller.rollSubmitted,
      rollResolved: controller.rollResolved,
      resolverOutputArrived: controller.resolverOutputArrived,
      dismiss: controller.dismiss,
    }),
    [state, controller],
  );
}
