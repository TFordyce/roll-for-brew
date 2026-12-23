import {
  castRecapPhase,
  defaultStepStatus,
  defaultTermForStep,
  humanKind,
  isKnownTraceStepKind,
  playedBy,
  TRACE_STEP_KINDS,
} from "./traceStepRegistry";
import type {
  AdvantageResolution,
  ApiRecapTraceStep,
  RawTraceStep,
  RecapPhaseLabel,
  ResolutionTraceStep,
  ResolverPhaseTag,
  RollRowTerm,
  StepCastPhaseLookup,
  StepNames,
  StepOf,
  StepRecapContext,
  StepStatus,
  StepStatusContext,
  StepTermContext,
  TraceStepDetail,
  TraceStepOutcome,
} from "./traceStepTypes";

type DynamicStepEntry = {
  sentence: (ctx: StepRecapContext<TraceStepDetail["kind"]>) => string;
  status: (ctx: StepStatusContext<TraceStepDetail["kind"]>) => StepStatus;
  recapPhase: (step: ResolutionTraceStep, castPhase: StepCastPhaseLookup) => RecapPhaseLabel;
  traceOnly?: true;
  rendersOwnNegatedSentence?: true;
  omitsCompelledSuffix?: true;
  term?: (ctx: StepTermContext<TraceStepDetail["kind"]>) => RollRowTerm | null;
};

const UNKNOWN_STEP_ENTRY: {
  sentence: (ctx: StepRecapContext<"unknown">) => string;
  status: (ctx: StepStatusContext<"unknown">) => StepStatus;
  recapPhase: (step: StepOf<"unknown">, castPhase: StepCastPhaseLookup) => RecapPhaseLabel;
} = {
  sentence: ({ detail, names: { target, caster, cardName } }) =>
    cardName ? `${playedBy(caster, cardName)} on ${target}` : humanKind(detail.rawKind),
  status: defaultStepStatus,
  recapPhase: castRecapPhase,
};

function entryForDetail(detail: TraceStepDetail): DynamicStepEntry {
  if (detail.kind === "unknown") return UNKNOWN_STEP_ENTRY as DynamicStepEntry;
  return TRACE_STEP_KINDS[detail.kind] as unknown as DynamicStepEntry;
}

function parseTraceStepDetail(raw: RawTraceStep): TraceStepDetail {
  if (isKnownTraceStepKind(raw.display_kind)) {
    return TRACE_STEP_KINDS[raw.display_kind].parse(raw);
  }
  return { kind: "unknown", rawKind: raw.display_kind };
}

function toTraceStep(raw: RawTraceStep): ResolutionTraceStep {
  return {
    index: raw.index,
    displayKind: raw.display_kind,
    detail: parseTraceStepDetail(raw),
    sourceCast: {
      castId: raw.source_cast?.cast_id ?? null,
      activeEffectId: raw.source_cast?.active_effect_id ?? null,
      cardName: raw.source_cast?.card_name ?? null,
      casterPlayerId: raw.source_cast?.caster_player_id ?? null,
    },
    targetPlayer: raw.target_player,
    before: raw.before,
    after: raw.after,
    outcome: raw.outcome,
    negated: raw.negated ?? false,
    backfire: raw.backfire ?? false,
  };
}

export function parseResolutionTrace(raw: unknown): ResolutionTraceStep[] {
  if (!Array.isArray(raw)) return [];
  return (raw as RawTraceStep[]).map(toTraceStep);
}

export function parseApiResolutionTrace(steps: readonly ApiRecapTraceStep[]): ResolutionTraceStep[] {
  return steps.map((s) => {
    const rawForDetail = {
      ...(s.extras ?? {}),
      display_kind: s.displayKind,
    } as RawTraceStep;
    return {
      index: s.index,
      displayKind: s.displayKind,
      detail: parseTraceStepDetail(rawForDetail),
      sourceCast: {
        castId: s.sourceCast.castId,
        activeEffectId: s.sourceCast.activeEffectId,
        cardName: s.sourceCast.cardName,
        casterPlayerId: s.sourceCast.casterPlayerId,
      },
      targetPlayer: s.targetPlayer,
      before: {
        type: s.before.type as ResolutionTraceStep["before"]["type"],
        value: (s.before.value ?? null) as ResolutionTraceStep["before"]["value"],
      },
      after: {
        type: s.after.type as ResolutionTraceStep["after"]["type"],
        value: (s.after.value ?? null) as ResolutionTraceStep["after"]["value"],
      },
      outcome: s.outcome as TraceStepOutcome,
      negated: s.negated,
      backfire: s.backfire,
    };
  });
}

export function sentenceForStep(
  step: ResolutionTraceStep,
  names: StepNames,
  displayName: (playerId: string) => string,
  advantage: AdvantageResolution | null,
): string {
  const entry = entryForDetail(step.detail);
  if (step.negated && !entry.rendersOwnNegatedSentence) {
    return `${names.target}'s ${humanKind(step.displayKind)} was negated`;
  }
  return entry.sentence({ step, detail: step.detail, names, displayName, advantage });
}

export function statusForStep(
  step: ResolutionTraceStep,
  advantage: AdvantageResolution | null,
): StepStatus {
  if (step.negated) return { label: "negated", kind: "negated" };
  return entryForDetail(step.detail).status({ step, detail: step.detail, advantage });
}

export function recapPhaseForStep(
  step: ResolutionTraceStep,
  castPhase: StepCastPhaseLookup,
): RecapPhaseLabel {
  return entryForDetail(step.detail).recapPhase(step, castPhase);
}

export function isTraceOnlyStep(step: ResolutionTraceStep): boolean {
  return entryForDetail(step.detail).traceOnly === true;
}

export function omitsCompelledSuffix(step: ResolutionTraceStep): boolean {
  return entryForDetail(step.detail).omitsCompelledSuffix === true;
}

export function termForStep(
  playerId: string,
  step: ResolutionTraceStep,
  displayName: (playerId: string) => string,
): RollRowTerm | null {
  const cardName = step.sourceCast.cardName;
  const casterName = step.sourceCast.casterPlayerId ? displayName(step.sourceCast.casterPlayerId) : null;
  const entry = entryForDetail(step.detail);
  const ctx = { playerId, step, detail: step.detail, cardName, casterName };
  if (entry.term) return entry.term(ctx);
  return defaultTermForStep(ctx);
}

export function resolverPhaseForKind(displayKind: string): ResolverPhaseTag | null {
  if (!isKnownTraceStepKind(displayKind)) return null;
  return TRACE_STEP_KINDS[displayKind].resolverPhase;
}
