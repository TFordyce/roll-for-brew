import type { AdvanceOutcomeResponse, ApiClient } from "./client";
import type { RoundRevealedPayload } from "@/lib/supabase/realtime";

export type RevealedRoll = RoundRevealedPayload["rolls"][number];

export type NoopReason =
  | "round_not_found"
  | "round_not_closed"
  | "no_window"
  | "window_open"
  | "layer_incomplete"
  | "revolt_pick_pending";

export type FinalizationOutcome =
  | {
      outcome: "brewer";
      layer: number;
      brewerId: string;
      cupsMade: number;
      rolls: RevealedRoll[];
      replayPending: boolean;
    }
  | {
      outcome: "tie";
      layer: number;
      tiedPlayerIds: string[];
      rolloff: boolean;
    }
  | { outcome: "noop"; reason: NoopReason };

export type LayerRolls = { layer: number; rolls: RevealedRoll[] };

export type LayerOutcome = (
  | FinalizationOutcome
  | {
      outcome: "windowOpened";
      layer: number;
      windowClosed: boolean;
      finalization: FinalizationOutcome | null;
    }
) & {
  layerRolls?: LayerRolls;
  /** rooms.version of an API commit, which has already broadcast. Absent on a noop. */
  version?: number;
};

function toFinalizationOutcome(raw: AdvanceOutcomeResponse): FinalizationOutcome {
  switch (raw.outcome) {
    case "brewer":
      return {
        outcome: "brewer",
        layer: raw.layer ?? 0,
        brewerId: raw.brewerId ?? "",
        cupsMade: raw.cupsMade ?? 0,
        rolls: raw.rolls ?? [],
        replayPending: raw.replayPending ?? false,
      };
    case "tie":
      return {
        outcome: "tie",
        layer: raw.layer ?? 0,
        tiedPlayerIds: raw.tiedPlayerIds ?? [],
        rolloff: raw.rolloff ?? false,
      };
    default:
      return { outcome: "noop", reason: (raw.reason ?? "layer_incomplete") as NoopReason };
  }
}

export function toLayerOutcome(raw: AdvanceOutcomeResponse): LayerOutcome {
  const outcome: LayerOutcome =
    raw.outcome === "windowOpened"
      ? {
          outcome: "windowOpened",
          layer: raw.layer ?? 0,
          windowClosed: raw.windowClosed ?? false,
          finalization: raw.finalization ? toFinalizationOutcome(raw.finalization) : null,
        }
      : toFinalizationOutcome(raw);
  if (raw.layerRolls) {
    outcome.layerRolls = raw.layerRolls;
  }
  if (raw.version != null) outcome.version = raw.version;
  return outcome;
}

export async function finalizeLayer(
  api: Pick<ApiClient, "finalizeLayer">,
  roundId: string,
): Promise<LayerOutcome> {
  return toLayerOutcome(await api.finalizeLayer(roundId));
}

export async function advanceLayer(
  api: Pick<ApiClient, "advanceLayer">,
  roundId: string,
): Promise<LayerOutcome> {
  return toLayerOutcome(await api.advanceLayer(roundId));
}
