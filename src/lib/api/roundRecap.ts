import { ApiError, type ApiClient, type RoundRecapResponse } from "./client";
import type { CompletedLayer, LayerRoll } from "./types";
import { parseResolutionTrace, type ResolutionTraceStep } from "@/lib/game/traceStepKinds";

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
};

export type LayerParticipant = { layer: number; playerId: string };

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
};

export type ReactionSkip = { playerId: string; reason: "vote" | "timeout" };

type RawScrappedGenerationRoll = {
  player_id: string;
  layer: number;
  value: number;
  modifier_snapshot: number | null;
  discarded_value: number | null;
  entered_by_admin: boolean | null;
};

type RawScrappedGeneration = {
  generation: number;
  brewer_id: string | null;
  cups_made: number | null;
  brewer_modifier_gain: number | null;
  resolved_at: string | null;
  resolution_trace: unknown;
  players?: RawSummaryEntry[] | null;
  rolls: RawScrappedGenerationRoll[] | null;
  layer_participants: { layer: number; player_id: string }[] | null;
};

type RawSummaryEntry = {
  player_id: string;
  roll: number;
  snapshot: number;
  composed: number;
  total: number;
  nat: "nat1" | "nat20" | null;
  dice_reduced: boolean | null;
};

function groupRollsByLayer(rows: readonly (LayerRoll & { layer: number })[]): CompletedLayer[] {
  const byLayer = new Map<number, LayerRoll[]>();
  for (const { layer, ...roll } of rows) {
    const bucket = byLayer.get(layer) ?? [];
    bucket.push(roll);
    byLayer.set(layer, bucket);
  }
  return [...byLayer.entries()].sort(([a], [b]) => a - b).map(([layer, rolls]) => ({ layer, rolls }));
}

export function parseResolutionSummary(raw: RawSummaryEntry[] | null | undefined): ResolutionSummaryEntry[] | null {
  if (!Array.isArray(raw)) return null;
  return raw.map((p) => ({
    playerId: p.player_id,
    roll: Number(p.roll),
    snapshot: Number(p.snapshot),
    composed: Number(p.composed),
    total: Number(p.total),
    nat: p.nat ?? null,
    diceReduced: p.dice_reduced ?? false,
  }));
}

function parseScrappedGeneration(raw: RawScrappedGeneration): ScrappedGeneration {
  return {
    generation: raw.generation,
    brewerId: raw.brewer_id ?? null,
    cupsMade: raw.cups_made ?? null,
    brewerModifierGain: raw.brewer_modifier_gain ?? null,
    resolvedAt: raw.resolved_at ?? null,
    trace: parseResolutionTrace(raw.resolution_trace),
    summary: parseResolutionSummary(raw.players),
    layers: groupRollsByLayer(
      (raw.rolls ?? []).map((row) => ({
        layer: row.layer,
        playerId: row.player_id,
        value: row.value,
        modifierSnapshot: row.modifier_snapshot ?? 0,
        discardedValue: row.discarded_value ?? null,
        enteredByAdmin: row.entered_by_admin ?? false,
      })),
    ),
    layerParticipants: (raw.layer_participants ?? []).map((lp) => ({
      layer: lp.layer,
      playerId: lp.player_id,
    })),
  };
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
  const scrapped = Array.isArray(raw.scrappedGenerations)
    ? (raw.scrappedGenerations as RawScrappedGeneration[])
    : [];
  return {
    resolved: raw.resolved,
    layerZeroOutcome: (raw.layerZeroOutcome as "brewer" | "tie" | null) ?? null,
    trace: parseResolutionTrace(raw.trace),
    summary: raw.players
      ? raw.players.map((p) => ({
          playerId: p.playerId,
          roll: p.roll,
          snapshot: p.snapshot,
          composed: p.composed,
          total: p.total,
          nat: (p.nat as "nat1" | "nat20" | null) ?? null,
          diceReduced: p.diceReduced,
        }))
      : null,
    provisional: raw.provisional,
    scrappedGenerations: scrapped.map(parseScrappedGeneration),
    layers: groupRollsByLayer(raw.layers),
    layerParticipants: raw.layerParticipants,
    reactionSkips: raw.reactionSkips.map((r) => ({
      playerId: r.playerId,
      reason: r.reason as "vote" | "timeout",
    })),
    casts: raw.casts.map((c) => ({
      ...c,
      phase: c.phase as "preroll" | "reaction",
    })),
  };
}
