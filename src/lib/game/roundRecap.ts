import type {
  LayerParticipant,
  ReactionSkip,
  RoundRecapCast,
  RoundRecapData,
  ScrappedGeneration,
  SwapRolloff,
} from "@/lib/api/roundRecap";
import type { CompletedLayer, LayerRoll } from "@/lib/api/types";
import { classifyRollCalculation } from "@/lib/game/rollCalculation";
import { joinNames } from "@/lib/game/displayName";
import {
  formatTraceValue,
  isTraceOnlyStep,
  omitsCompelledSuffix,
  recapPhaseForStep,
  sentenceForStep,
  statusForStep,
  termForStep,
  type AdvantageResolution,
  type CastState,
  type RecapPhaseLabel,
  type ResolutionTraceStep,
  type RollRowTerm,
  type StepCastPhaseLookup,
} from "@/lib/game/traceStepKinds";

export type { CastState, RecapPhaseLabel, RecapPhaseLabel as PhaseLabel, RollRowTerm };

export type RerollChainLevel = {
  layer: number;
  roll: number;
  modifier: number;
  nat: "nat1" | "nat20" | null;
  badgeValue: number;
  tied: boolean;
  rolloff?: "swap" | "teaMaker";
};

function tieLayerStanding(roll: number, modifier: number): { nat: "nat1" | "nat20" | null; badgeValue: number } {
  const calc = classifyRollCalculation(roll, modifier);
  return calc.kind === "sum" ? { nat: null, badgeValue: calc.total } : { nat: calc.kind, badgeValue: roll };
}

export function buildRerollChain(
  playerId: string,
  layers: CompletedLayer[],
  layerParticipants: LayerParticipant[],
  swapRolloffs: SwapRolloff[] = [],
  teaMakerRolloffLayers: number[] = [],
): RerollChainLevel[] {
  const rollsByLayer = new Map(layers.map((l) => [l.layer, l.rolls]));
  const inLayer = (layer: number) =>
    layerParticipants.some((lp) => lp.layer === layer && lp.playerId === playerId);

  const pickByLayer = new Map<number, "high" | "low" | "teaMaker">([
    ...swapRolloffs.map((r) => [r.layer, r.end] as const),
    ...teaMakerRolloffLayers.map((layer) => [layer, "teaMaker"] as const),
  ]);

  // A player can sit out a card's roll-off and still be in a later Layer.
  const lastLayer = Math.max(0, ...layerParticipants.map((lp) => lp.layer));
  const chain: RerollChainLevel[] = [];
  for (let layer = 1; layer <= lastLayer; layer += 1) {
    const own = inLayer(layer) ? rollsByLayer.get(layer)?.find((r) => r.playerId === playerId) : undefined;
    if (!own) continue;
    const pick = pickByLayer.get(layer);
    const tied = inLayer(layer + 1) && pickByLayer.get(layer + 1) === pick;
    chain.push(
      pick === undefined
        ? {
            layer,
            roll: own.value,
            modifier: own.modifierSnapshot,
            ...tieLayerStanding(own.value, own.modifierSnapshot),
            tied,
          }
        : {
            layer,
            roll: own.value,
            modifier: 0,
            nat: null,
            badgeValue: own.value,
            tied,
            rolloff: pick === "teaMaker" ? "teaMaker" : "swap",
          },
    );
  }
  return chain;
}

export type CastChip = {
  castId: string;
  cardName: string;
  casterName: string;
  state: CastState;
  compelledBy?: string;
};

export type BeforeAfter = {
  label: string;
  from: string;
  to: string;
  unchanged: boolean;
};

export type RecapStep = {
  displayIndex: string;
  castId: string | null;
  displayKind: string;
  sentence: string;
  targetPlayer: string | null;
  casterPlayerId: string | null;
  beforeAfter: BeforeAfter | null;
  statusLabel: string;
  statusKind: CastState | "pending";
  pending: boolean;
};

type PhasedRecapStep = RecapStep & { phase: RecapPhaseLabel };

export type PhaseGroup = {
  label: RecapPhaseLabel;
  steps: RecapStep[];
};

export type RoundRecapModel = {
  hasContent: boolean;
  castStrip: CastChip[];
  phases: PhaseGroup[];
  showReorderCaption: boolean;
  endedInTieBreak: boolean;
  rows: RollRow[];
  provisional: boolean;
};

export type RollRow = {
  playerId: string;
  roll: number;
  discardedRoll: number | null;
  enteredByAdmin: boolean;
  snapshot: number;
  composed: number | null;
  total: number | null;
  nat: "nat1" | "nat20" | null;
  diceReduced: boolean;
  badgeValue: number | null;
  terms: RollRowTerm[];
  provisional: boolean;
  degraded: boolean;
};

export type BuildRoundRecapArgs = {
  data: RoundRecapData;
  displayName: (playerId: string) => string;
  traceOnly?: boolean;
};

const BREWMAGEDDON = "Brewmageddon";

function termsFor(
  playerId: string,
  trace: ResolutionTraceStep[],
  displayName: (playerId: string) => string,
): RollRowTerm[] {
  const terms: RollRowTerm[] = [];
  for (const step of trace) {
    const term = termForStep(playerId, step, displayName);
    if (term) terms.push(term);
  }
  return terms;
}

function buildRows(
  data: RoundRecapData,
  displayName: (playerId: string) => string,
  layerZero: LayerRoll[],
  rollByPlayer: Map<string, LayerRoll>,
): RollRow[] {
  if (data.summary) {
    return data.summary.map((entry) => {
      const revealed = rollByPlayer.get(entry.playerId);
      return {
        playerId: entry.playerId,
        roll: entry.roll,
        discardedRoll: revealed?.discardedValue ?? null,
        enteredByAdmin: revealed?.enteredByAdmin ?? false,
        snapshot: entry.snapshot,
        composed: entry.composed,
        total: entry.total,
        nat: entry.nat,
        diceReduced: entry.diceReduced,
        badgeValue: entry.nat ? entry.roll : entry.total,
        terms: termsFor(entry.playerId, data.trace, displayName),
        provisional: data.provisional,
        degraded: false,
      };
    });
  }

  return layerZero.map((r) => ({
    playerId: r.playerId,
    roll: r.value,
    discardedRoll: r.discardedValue,
    enteredByAdmin: r.enteredByAdmin,
    snapshot: r.modifierSnapshot,
    composed: null,
    total: null,
    nat: null,
    diceReduced: false,
    badgeValue: null,
    terms: termsFor(r.playerId, data.trace, displayName),
    provisional: data.provisional,
    degraded: true,
  }));
}

function pillLabel(type: string): string {
  if (type === "roll") return "roll";
  if (type === "modifier") return "mod";
  return "";
}

type AdvantageContext = {
  rollByPlayer: Map<string, LayerRoll>;
  cancelledTargets: Set<string>;
};

function buildAdvantageContext(
  trace: ResolutionTraceStep[],
  rollByPlayer: Map<string, LayerRoll>,
): AdvantageContext {
  const advTargets = new Set<string>();
  const disadvTargets = new Set<string>();
  for (const step of trace) {
    if (!step.targetPlayer || step.negated || step.backfire) continue;
    if (step.outcome === "blocked" || step.outcome === "backfired") continue;
    if (step.detail.kind === "advantage") advTargets.add(step.targetPlayer);
    else if (step.detail.kind === "disadvantage") disadvTargets.add(step.targetPlayer);
  }
  const cancelledTargets = new Set<string>();
  for (const pid of advTargets) {
    if (disadvTargets.has(pid) && (rollByPlayer.get(pid)?.discardedValue ?? null) === null) {
      cancelledTargets.add(pid);
    }
  }
  return { rollByPlayer, cancelledTargets };
}

function advantageResolutionFor(
  step: ResolutionTraceStep,
  adv: AdvantageContext,
): AdvantageResolution | null {
  if (step.detail.kind !== "advantage" && step.detail.kind !== "disadvantage") return null;
  if (!step.targetPlayer || step.negated || step.backfire) return null;
  if (step.outcome === "blocked" || step.outcome === "backfired") return null;

  const roll = adv.rollByPlayer.get(step.targetPlayer);
  if (roll && roll.discardedValue !== null) {
    return { kind: "dice", kept: roll.value, discarded: roll.discardedValue };
  }
  if (adv.cancelledTargets.has(step.targetPlayer)) {
    return { kind: "cancelled" };
  }
  return null;
}

function resolvedCastState(
  cast: RoundRecapCast,
  steps: ResolutionTraceStep[],
  adv: AdvantageContext,
): CastState {
  if (cast.negated) return "negated";
  if (cast.redirectedToCastId) return "redirected";

  const own = steps.filter((s) => s.sourceCast.castId === cast.castId);
  if (own.some((s) => s.outcome === "backfired" || s.backfire)) return "backfired";
  if (own.some((s) => s.outcome === "blocked")) return "blocked";
  if (own.some((s) => s.outcome === "applied" || advantageResolutionFor(s, adv) !== null)) return "applied";
  return "no-op";
}

function compelledSuffix(compelledBy: string | undefined): string {
  return compelledBy ? ` (compelled by ${compelledBy})` : "";
}

function buildCastStrip(
  casts: RoundRecapCast[],
  live: boolean,
  trace: ResolutionTraceStep[],
  advContext: AdvantageContext,
  displayName: (playerId: string) => string,
  compelledByOf: (castId: string | null) => string | undefined,
): CastChip[] {
  return casts.map((c) => {
    const compelledBy = compelledByOf(c.castId);
    return {
      castId: c.castId,
      cardName: c.cardName,
      casterName: displayName(c.casterPlayerId),
      state: live
        ? c.onStack
          ? "on-stack"
          : "armed"
        : resolvedCastState(c, trace, advContext),
      ...(compelledBy ? { compelledBy } : {}),
    };
  });
}

function buildLiveSteps(
  casts: RoundRecapCast[],
  displayName: (playerId: string) => string,
  compelledByOf: (castId: string | null) => string | undefined,
): PhasedRecapStep[] {
  return casts
    .filter((c) => !c.targetPending)
    .map((c) => {
      const cName = displayName(c.casterPlayerId);
      const t = c.targetPlayerId ? displayName(c.targetPlayerId) : "the table";
      const compelledBy = compelledByOf(c.castId);
      const sentence =
        c.effectKind === "forfeit"
          ? `${cName} forfeited ${c.cardName} to ${compelledBy ?? BREWMAGEDDON}`
          : `${cName} played ${c.cardName}${c.targetPlayerId ? ` on ${t}` : ""}${compelledSuffix(compelledBy)}`;
      return {
        phase: c.phase === "reaction" ? "Reaction window" : "Before the roll",
        displayIndex: "·",
        castId: c.castId,
        displayKind: c.effectKind ?? "spell",
        sentence,
        targetPlayer: c.targetPlayerId,
        casterPlayerId: c.casterPlayerId,
        beforeAfter: null,
        statusLabel: "on stack",
        statusKind: "pending",
        pending: true,
      };
    });
}

function buildResolvedSteps(
  trace: ResolutionTraceStep[],
  displayName: (playerId: string) => string,
  castPhase: StepCastPhaseLookup,
  advContext: AdvantageContext,
  compelledByOf: (castId: string | null) => string | undefined,
): PhasedRecapStep[] {
  return trace.map((step, i) => {
    const target = step.targetPlayer ? displayName(step.targetPlayer) : "the table";
    const caster = step.sourceCast.casterPlayerId ? displayName(step.sourceCast.casterPlayerId) : "";
    const cardName = step.sourceCast.cardName ?? "";
    const advantage = advantageResolutionFor(step, advContext);
    const status = statusForStep(step, advantage);
    const beforeAfter: BeforeAfter | null =
      step.before.type === "status"
        ? null
        : {
            label: pillLabel(step.before.type),
            from: formatTraceValue(step.before.value),
            to: formatTraceValue(step.after.value),
            unchanged: step.before.value === step.after.value,
          };
    const compelledBy = compelledByOf(step.sourceCast.castId);
    const sentence = sentenceForStep(
      step,
      {
        target,
        caster,
        cardName,
        compelledBy: compelledBy ?? BREWMAGEDDON,
      },
      displayName,
      advantage,
    );
    return {
      phase: recapPhaseForStep(step, castPhase),
      displayIndex: String(i + 1),
      castId: step.sourceCast.castId,
      displayKind: step.displayKind,
      sentence: omitsCompelledSuffix(step) ? sentence : sentence + compelledSuffix(compelledBy),
      targetPlayer: step.targetPlayer,
      casterPlayerId: step.sourceCast.casterPlayerId,
      beforeAfter,
      statusLabel: status.label,
      statusKind: status.kind,
      pending: false,
    };
  });
}

const SKIP_REASON_TEXT: Record<ReactionSkip["reason"], string> = {
  vote: "skipped by vote",
  timeout: "timed out after 5 minutes",
};

function insertReactionSkips(
  steps: PhasedRecapStep[],
  skips: ReactionSkip[],
  displayName: (playerId: string) => string,
): PhasedRecapStep[] {
  if (skips.length === 0) return steps;

  const reasons = [...new Set(skips.map((s) => s.reason))];
  const sentence = reasons
    .map((reason) => {
      const names = skips.filter((s) => s.reason === reason).map((s) => displayName(s.playerId));
      return `${joinNames(names, "")}: ${SKIP_REASON_TEXT[reason]}`;
    })
    .join("; ");
  const line: PhasedRecapStep = {
    phase: "Reaction window",
    displayIndex: "",
    castId: null,
    displayKind: "not_heard_from",
    sentence: `Not heard from ${sentence}`,
    targetPlayer: null,
    casterPlayerId: null,
    beforeAfter: null,
    statusLabel: reasons.length === 1 && reasons[0] === "timeout" ? "timed out" : "skipped",
    statusKind: "no-op",
    pending: false,
  };

  const lastReaction = steps.map((s) => s.phase).lastIndexOf("Reaction window");
  const firstOutcome = steps.findIndex((s) => s.phase === "Outcome");
  const at = lastReaction >= 0 ? lastReaction + 1 : firstOutcome >= 0 ? firstOutcome : steps.length;
  return [...steps.slice(0, at), line, ...steps.slice(at)];
}

function groupByPhase(steps: PhasedRecapStep[]): PhaseGroup[] {
  const groups: PhaseGroup[] = [];
  for (const step of steps) {
    const last = groups[groups.length - 1];
    if (last && last.label === step.phase) {
      last.steps.push(step);
    } else {
      groups.push({ label: step.phase, steps: [step] });
    }
  }
  return groups;
}

export function buildRoundRecap({
  data,
  displayName,
  traceOnly = false,
}: BuildRoundRecapArgs): RoundRecapModel {
  const live = !data.resolved && !data.provisional;
  const casts = [...data.casts].sort((a, b) => a.seq - b.seq);

  const traceDriven =
    !live &&
    casts.length === 0 &&
    data.trace.length > 0 &&
    (traceOnly || data.trace.some(isTraceOnlyStep));
  const layerZero = data.layers.find((l) => l.layer === 0)?.rolls ?? [];
  const rollByPlayer = new Map(layerZero.map((r) => [r.playerId, r]));
  const rows = buildRows(data, displayName, layerZero, rollByPlayer);

  if (casts.length === 0 && !traceDriven && data.reactionSkips.length === 0) {
    return {
      hasContent: false,
      castStrip: [],
      phases: [],
      showReorderCaption: false,
      endedInTieBreak: false,
      rows,
      provisional: data.provisional,
    };
  }

  const castById = new Map(casts.map((c) => [c.castId, c]));
  const castPhase: StepCastPhaseLookup = (castId) => castById.get(castId)?.phase;
  const advContext = buildAdvantageContext(data.trace, rollByPlayer);
  const compelledByOf = (castId: string | null): string | undefined => {
    const compelledByCastId = castId ? castById.get(castId)?.compelledByCastId : null;
    if (!compelledByCastId) return undefined;
    return castById.get(compelledByCastId)?.cardName ?? BREWMAGEDDON;
  };

  const castStrip = buildCastStrip(casts, live, data.trace, advContext, displayName, compelledByOf);
  const ordered = live
    ? buildLiveSteps(casts, displayName, compelledByOf)
    : buildResolvedSteps(data.trace, displayName, castPhase, advContext, compelledByOf);
  const withSkips = insertReactionSkips(ordered, data.reactionSkips, displayName);

  return {
    hasContent: true,
    castStrip,
    phases: groupByPhase(data.provisional ? withSkips.filter((s) => s.phase !== "Outcome") : withSkips),
    showReorderCaption: !live && castStrip.length > 1,
    endedInTieBreak:
      !live &&
      !data.provisional &&
      data.layerZeroOutcome === "tie" &&
      !data.trace.some((s) => s.detail.kind === "named_tea_maker_rolloff" && s.detail.rolloffOpponents.length > 0),
    rows,
    provisional: data.provisional,
  };
}

export type ScrappedGenerationRollRow = {
  playerId: string;
  row: RollRow;
  isBrewer: boolean;
  rerollChain: RerollChainLevel[];
};

export type ScrappedGenerationRecap = {
  generation: number;
  brewerId: string | null;
  cupsMade: number | null;
  brewerModifierGain: number | null;
  recap: RoundRecapModel;
  firstAttemptRolls: ScrappedGenerationRollRow[];
  wentToTieBreak: boolean;
};

export function buildScrappedGenerationRecap(
  gen: ScrappedGeneration,
  displayName: (playerId: string) => string,
  roster: string[] = [],
): ScrappedGenerationRecap {
  const rolloffLayers = new Set([...gen.swapRolloffs.map((r) => r.layer), ...gen.teaMakerRolloffLayers]);
  const wentToTieBreak = gen.layers.some((l) => l.layer > 0 && !rolloffLayers.has(l.layer));
  const recap = buildRoundRecap({
    data: {
      resolved: true,
      layerZeroOutcome: wentToTieBreak ? "tie" : "brewer",
      trace: gen.trace,
      casts: [],
      scrappedGenerations: [],
      summary: gen.summary,
      provisional: false,
      layers: gen.layers,
      layerParticipants: gen.layerParticipants,
      reactionSkips: [],
      swapRolloffs: gen.swapRolloffs,
      teaMakerRolloffLayers: gen.teaMakerRolloffLayers,
    },
    displayName,
    traceOnly: true,
  });

  const layerZeroRolls = gen.layers.find((l) => l.layer === 0)?.rolls ?? [];
  const rollByPlayer = new Map(layerZeroRolls.map((r) => [r.playerId, r]));
  const gen0Order = gen.layerParticipants.filter((lp) => lp.layer === 0).map((lp) => lp.playerId);
  const orderedPlayerIds = [
    ...roster.filter((id) => rollByPlayer.has(id)),
    ...gen0Order.filter((id) => rollByPlayer.has(id) && !roster.includes(id)),
    ...layerZeroRolls
      .map((r) => r.playerId)
      .filter((id) => !roster.includes(id) && !gen0Order.includes(id)),
  ];
  const rowByPlayer = new Map(recap.rows.map((r) => [r.playerId, r]));
  const firstAttemptRolls: ScrappedGenerationRollRow[] = orderedPlayerIds.flatMap((playerId) => {
    const row = rowByPlayer.get(playerId);
    if (!row) return [];
    return [
      {
        playerId,
        row,
        isBrewer: gen.brewerId === playerId,
        rerollChain: buildRerollChain(
          playerId,
          gen.layers,
          gen.layerParticipants,
          gen.swapRolloffs,
          gen.teaMakerRolloffLayers,
        ),
      },
    ];
  });

  return {
    generation: gen.generation,
    brewerId: gen.brewerId,
    cupsMade: gen.cupsMade,
    brewerModifierGain: gen.brewerModifierGain,
    recap,
    firstAttemptRolls,
    wentToTieBreak,
  };
}
