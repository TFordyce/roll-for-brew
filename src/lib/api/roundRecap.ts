import { ApiError, type ApiClient, type RoundRecapResponse } from "./client";
import type { CompletedLayer, LayerRoll } from "./types";
import { parseApiResolutionTrace, type ResolutionTraceStep } from "@/lib/game/traceStepKinds";

export type RoundRecapCast = {
  castId: string;
  seq: number;
  cardName: string;
  casterPlayerId: string;
  targetPlayerId: string | null;
  targetPending: boolean;
  effectKind: string | null;
  phase: "preroll" | "reaction";
  negated: boolean;
  redirectedToCastId: string | null;
  compelledByCastId: string | null;
  onStack: boolean;
};

export type ScrappedGeneration = {
  generation: number;
  brewerId: string | null;
  cupsMade: number | null;
  brewerModifierGain: number | null;
  resolvedAt: string | null;
  trace: ResolutionTraceStep[];
  summary: ResolutionSummaryEntry[] | null;
  layers: CompletedLayer[];
  layerParticipants: LayerParticipant[];
  swapRolloffs: SwapRolloff[];
  teaMakerRolloffLayers: number[];
};

export type LayerParticipant = { layer: number; playerId: string };

/** A Layer that decided who a card swaps, not who brews (#707). */
export type SwapRolloff = { layer: number; end: "high" | "low" };

export type ResolutionSummaryEntry = {
  playerId: string;
  roll: number;
  snapshot: number;
  composed: number;
  total: number;
  nat: "nat1" | "nat20" | null;
  diceReduced: boolean;
};

export type RoundRecapData = {
  resolved: boolean;
  layerZeroOutcome: "brewer" | "tie" | null;
  trace: ResolutionTraceStep[];
  summary: ResolutionSummaryEntry[] | null;
  provisional: boolean;
  casts: RoundRecapCast[];
  scrappedGenerations: ScrappedGeneration[];
  layers: CompletedLayer[];
  layerParticipants: LayerParticipant[];
  reactionSkips: ReactionSkip[];
  swapRolloffs: SwapRolloff[];
  teaMakerRolloffLayers: number[];
};

export type ReactionSkip = { playerId: string; reason: "vote" | "timeout" };

function groupRollsByLayer(rows: readonly (LayerRoll & { layer: number })[]): CompletedLayer[] {
  const byLayer = new Map<number, LayerRoll[]>();
  for (const { layer, ...roll } of rows) {
    const bucket = byLayer.get(layer) ?? [];
    bucket.push(roll);
    byLayer.set(layer, bucket);
  }
  return [...byLayer.entries()].sort(([a], [b]) => a - b).map(([layer, rolls]) => ({ layer, rolls }));
}

function mapSummary(
  players: RoundRecapResponse["players"],
): ResolutionSummaryEntry[] | null {
  if (!players) return null;
  return players.map((p) => ({
    playerId: p.playerId,
    roll: p.roll,
    snapshot: p.snapshot,
    composed: p.composed,
    total: p.total,
    nat: p.nat ?? null,
    diceReduced: p.diceReduced,
  }));
}

// The API's refusals that mean "no Recap for this caller", not a fault.
const EXPECTED_REFUSALS = new Set(["round_not_found", "recap_not_in_room"]);

export async function getRoundRecap(
  api: Pick<ApiClient, "getRoundRecap">,
  roundId: string,
): Promise<RoundRecapData | null> {
  try {
    return parseRoundRecap(await api.getRoundRecap(roundId));
  } catch (error) {
    if (!(error instanceof ApiError && error.code && EXPECTED_REFUSALS.has(error.code))) {
      console.error("getRoundRecap failed", error);
    }
    return null;
  }
}

function parseRoundRecap(raw: RoundRecapResponse): RoundRecapData {
  return {
    resolved: raw.resolved,
    layerZeroOutcome: raw.layerZeroOutcome ?? null,
    trace: parseApiResolutionTrace(raw.trace),
    summary: mapSummary(raw.players),
    provisional: raw.provisional,
    scrappedGenerations: raw.scrappedGenerations.map((g) => ({
      generation: g.generation,
      brewerId: g.brewerId ?? null,
      cupsMade: g.cupsMade ?? null,
      brewerModifierGain: g.brewerModifierGain ?? null,
      resolvedAt: g.resolvedAt ?? null,
      trace: parseApiResolutionTrace(g.trace),
      summary: mapSummary(g.summary),
      layers: groupRollsByLayer(g.layers),
      layerParticipants: g.layerParticipants,
      swapRolloffs: g.swapRolloffs,
      teaMakerRolloffLayers: g.teaMakerRolloffLayers,
    })),
    layers: groupRollsByLayer(raw.layers),
    layerParticipants: raw.layerParticipants,
    reactionSkips: raw.reactionSkips,
    swapRolloffs: raw.swapRolloffs,
    teaMakerRolloffLayers: raw.teaMakerRolloffLayers,
    casts: raw.casts,
  };
}
