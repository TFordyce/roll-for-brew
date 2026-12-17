import type { ApiClient } from "@/lib/api/client";
import { advanceLayer, finalizeLayer, type LayerOutcome } from "@/lib/api/roundAdvancement";

export type AdvanceRoundEvent =
  | "reactionWindowChanged"
  | "layerRolled"
  | "pendingDieResolved"
  | "deferredTargetSet"
  | "revoltPickMade"
  | "stallCleared"
  | "roundClosed"
  | "lateDeclared";

export type AdvanceRoundApi = Pick<ApiClient, "advanceLayer" | "finalizeLayer">;

export type AdvanceRoundDeps = {
  advanceLayer: typeof advanceLayer;
  finalizeLayer: typeof finalizeLayer;
};

const defaultDeps: AdvanceRoundDeps = {
  advanceLayer,
  finalizeLayer,
};

/**
 * Advances a round through the C# API, which evaluates, commits, and broadcasts
 * in-transaction (ADR 0010, ADR 0011).
 */
export async function advanceRound(
  api: AdvanceRoundApi,
  roundId: string,
  event: AdvanceRoundEvent,
  deps: AdvanceRoundDeps = defaultDeps,
): Promise<LayerOutcome> {
  switch (event) {
    case "reactionWindowChanged":
      return deps.finalizeLayer(api, roundId);
    case "layerRolled":
    case "pendingDieResolved":
    case "deferredTargetSet":
    case "revoltPickMade":
    case "stallCleared":
    case "roundClosed":
    case "lateDeclared":
      return deps.advanceLayer(api, roundId);
  }
}
