import { joinNames } from "@/lib/game/displayName";
import {
  parseLastDripPassedOver,
  passedOverClause,
  type LastDripPassedOver,
  type RawLastDripPassedOver,
} from "@/lib/game/lastDrip";

// ---------------------------------------------------------------------------
// Resolver-pipeline phase tags shared with the snapshot corpus coverage guard
// and phasesWitnessedBy.
// ---------------------------------------------------------------------------

export const RESOLVER_PHASE_TAGS = [
  "0a", // Effect Invocation — materialise Saucerer's Apprentice copies
  "0b", // Effect Invocation — seize retarget + copy / seize outcome
  "1", // Cast-Log resolution — negate / redirect / counter chains
  "2", // ward projection — polarity × domain immunity filter
  "3-pre", // Calami-Tea per_round_dice_tick synthesis
  "3", // roll-input accounting — swap / flip / reroll / advantage / fixed / pair
  "4a", // modifier-bucket effects — flat / set / mult, per player
  "4b", // persistent modifier delta projection (rest-of-day transfers)
  "4b-pre", // Bitter Leech per-round tick synthesis
  "4c", // lowest_gains_highest_modifier (Broken Biscuit)
  "5", // brewer selection — declared > override > default
  "6", // Tea Heist outcomes — moved / fizzled / countered (issue #438; traced only, moved at finalize); Marked for Brew marks (#436)
] as const;

export type ResolverPhaseTag = (typeof RESOLVER_PHASE_TAGS)[number];

// ---------------------------------------------------------------------------
// Trace step model (contracted: common fields + discriminated `detail` union)
// ---------------------------------------------------------------------------

export type TraceStepOutcome = "applied" | "no-op" | "blocked" | "backfired";

export type TraceStepCondition = {
  firstDie: number;
  branch: "advantage" | "disadvantage" | "none";
  advantageAtOrAbove: number;
  disadvantageAtOrBelow: number;
};

export type OverrideCondition = "target_below_caster";

export type FailedOverrideCondition = {
  condition: OverrideCondition;
  targetRoll: number | null;
  casterRoll: number | null;
};

export type RollPairOp = "swap" | "min" | "max";

export type ImmunityTier = "declared_number" | "tea_maker_override" | "lowest_roller" | "all_immune";

export type ForfeitReason = "no_legal_target" | "stall" | "excluded" | "vote" | "timeout";

export type HeistFizzleReason = "victim_played_first" | "thief_hand_full";

export type DrawRedirectTrigger = "next_crit" | "next_draw";

export type OverrideNoopReason =
  | "no_previous_round"
  | "no_eligible_roller"
  | "target_absent"
  | "condition_not_met"
  | "pick_abandoned"
  | "pick_pending";

export type TraceStepDetail =
  | { kind: "advantage"; condition: TraceStepCondition | null }
  | { kind: "disadvantage"; condition: TraceStepCondition | null }
  | { kind: "conditional_advantage"; condition: TraceStepCondition | null }
  | { kind: "forced_reroll" }
  | { kind: "roll_flip" }
  | { kind: "roll_swap" }
  | { kind: "roll_pair_transform"; pairOp: RollPairOp | null }
  | { kind: "fixed_roll" }
  | { kind: "dice_tick"; die: number | null; rolled: number | null }
  | { kind: "flat_modifier"; courageToken: boolean }
  | { kind: "dice_modifier"; courageToken: boolean }
  | { kind: "modifier_multiplier" }
  | { kind: "set_modifier" }
  | { kind: "lowest_gains_highest_modifier" }
  | { kind: "persistent_modifier_transfer"; restOfDay: boolean }
  | { kind: "persistent_modifier_spend"; restOfDay: boolean }
  | { kind: "contested_negate"; d20: number | null; dc: number | null }
  | { kind: "redirect" }
  | { kind: "roll_exemption" }
  | { kind: "roll_frozen" }
  | { kind: "warded"; wardCastId: string | null; wardCardName: string | null }
  | { kind: "targeting_skip" }
  | { kind: "brewer_immunity"; tier: ImmunityTier | null; skippedCardName: string | null }
  | { kind: "earl_transfer"; newEarlPlayerId: string | null; forcingCardName: string | null }
  | { kind: "named_tea_maker_rolloff"; rolloffOpponents: string[] }
  | { kind: "brew_debt" }
  | { kind: "declared_number_tea_maker" }
  | {
      kind: "tea_maker_override";
      overrideReason: OverrideNoopReason | null;
      failedOverrideCondition: FailedOverrideCondition | null;
      pickedBy: string | null;
      passedOver: LastDripPassedOver[];
    }
  | { kind: "compel_cast"; compelledPlayerIds: string[] }
  | { kind: "forfeit"; compelledByCastId: string | null; reason: ForfeitReason | null }
  | { kind: "card_heist"; heistReason: HeistFizzleReason | null }
  | { kind: "draw_redirect"; redirectTrigger: DrawRedirectTrigger | null }
  | { kind: "copy" }
  | { kind: "seize" }
  | { kind: "unknown"; rawKind: string };

export type KnownTraceStepKind = Exclude<TraceStepDetail["kind"], "unknown">;

export type DetailOf<K extends TraceStepDetail["kind"]> = Extract<TraceStepDetail, { kind: K }>;

export type ResolutionTraceStep = {
  index: number;
  displayKind: string;
  detail: TraceStepDetail;
  sourceCast: {
    castId: string | null;
    activeEffectId: string | null;
    cardName: string | null;
    casterPlayerId: string | null;
  };
  targetPlayer: string | null;
  before: { type: string; value: number | string | null };
  after: { type: string; value: number | string | null };
  outcome: TraceStepOutcome;
  negated: boolean;
  backfire: boolean;
};

export type StepOf<K extends TraceStepDetail["kind"]> = Omit<ResolutionTraceStep, "detail"> & {
  detail: DetailOf<K>;
};

export type RawTraceStep = {
  index: number;
  display_kind: string;
  source_cast: {
    cast_id: string | null;
    active_effect_id: string | null;
    card_name: string | null;
    caster_player_id: string | null;
  };
  target_player: string | null;
  before: { type: string; value: number | string | null };
  after: { type: string; value: number | string | null };
  outcome: TraceStepOutcome;
  negated?: boolean;
  backfire?: boolean;
  dc_d20?: number | null;
  dc?: number | null;
  ward_cast_id?: string | null;
  ward_card_name?: string | null;
  rest_of_day?: boolean;
  op?: string | null;
  condition?: {
    first_die: number;
    branch: "advantage" | "disadvantage" | "none";
    advantage_at_or_above: number;
    disadvantage_at_or_below: number;
  } | null;
  die?: number | null;
  rolled?: number | null;
  compelled_player_ids?: string[];
  compelled_by?: string | null;
  reason?: ForfeitReason | null;
  heist_reason?: HeistFizzleReason | null;
  redirect_trigger?: DrawRedirectTrigger | null;
  override_reason?: OverrideNoopReason | null;
  override_condition?: OverrideCondition | null;
  target_roll?: number | null;
  caster_roll?: number | null;
  immunity_tier?: ImmunityTier | null;
  skipped_card_name?: string | null;
  picked_by?: string | null;
  new_earl_player_id?: string | null;
  forcing_card_name?: string | null;
  rolloff_opponent_ids?: string[] | null;
  passed_over?: RawLastDripPassedOver[] | null;
  courage_token?: boolean;
};

// ---------------------------------------------------------------------------
// Recap presentation types shared with roundRecap.ts
// ---------------------------------------------------------------------------

export type CastState =
  | "armed"
  | "on-stack"
  | "applied"
  | "negated"
  | "redirected"
  | "blocked"
  | "backfired"
  | "no-op";

export type RecapPhaseLabel = "Before the roll" | "Reaction window" | "Outcome";

export type RollRowTerm = {
  displayKind: string;
  domain: "roll" | "modifier" | "status";
  cardName: string | null;
  casterName: string | null;
  from: number | null;
  to: number | null;
  delta: number | null;
  struck: "warded" | "negated" | "redirected" | null;
  restOfDay: boolean;
  pending: boolean;
};

export type AdvantageResolution =
  | { kind: "dice"; kept: number; discarded: number }
  | { kind: "cancelled" };

export type StepNames = {
  target: string;
  caster: string;
  cardName: string;
  compelledBy: string;
};

export type StepStatus = { label: string; kind: CastState };

export type StepCastPhaseLookup = (castId: string) => "preroll" | "reaction" | undefined;

export type StepRecapContext<K extends TraceStepDetail["kind"]> = {
  step: StepOf<K>;
  detail: DetailOf<K>;
  names: StepNames;
  displayName: (playerId: string) => string;
  advantage: AdvantageResolution | null;
};

export type StepStatusContext<K extends TraceStepDetail["kind"]> = {
  step: StepOf<K>;
  detail: DetailOf<K>;
  advantage: AdvantageResolution | null;
};

export type StepTermContext<K extends TraceStepDetail["kind"]> = {
  playerId: string;
  step: StepOf<K>;
  detail: DetailOf<K>;
  cardName: string | null;
  casterName: string | null;
};

export type StepKindEntry<K extends KnownTraceStepKind> = {
  parse: (raw: RawTraceStep) => DetailOf<K>;
  sentence: (ctx: StepRecapContext<K>) => string;
  status: (ctx: StepStatusContext<K>) => StepStatus;
  recapPhase: (step: StepOf<K>, castPhase: StepCastPhaseLookup) => RecapPhaseLabel;
  /**
   * Resolver-pipeline phase header this step can only have come from, or `null`
   * when multiple phases emit it or structural rules in `phasesWitnessedBy`
   * classify it instead.
   */
  resolverPhase: ResolverPhaseTag | null;
  /** True when a step of this kind alone (with no casts) should render a Recap. */
  traceOnly?: true;
  /** True when the kind renders its own sentence even if `step.negated` is true. */
  rendersOwnNegatedSentence?: true;
  /** True when the sentence already includes `compelledBy` and skips the trailing suffix. */
  omitsCompelledSuffix?: true;
  /** Optional kind-specific `RollRowTerm` builder; omitted kinds use the standard builder. */
  term?: (ctx: StepTermContext<K>) => RollRowTerm | null;
};

/**
 * Exhaustive registry keyed by every known `TraceStepDetail["kind"]`.
 * Adding a new variant to `TraceStepDetail` without adding its entry here fails
 * TypeScript compilation.
 */
export type TraceStepKindTable = {
  [K in KnownTraceStepKind]: StepKindEntry<K>;
};

// ---------------------------------------------------------------------------
// Shared helpers for table entries
// ---------------------------------------------------------------------------

const CONTEST_COUNTERED = "countered";
const CONTEST_BACKFIRED = "backfired";
const CONTEST_NO_EFFECT = "no effect";

const HEIST_MOVED = "moved";
const HEIST_FIZZLED = "fizzled";
const HEIST_COUNTERED = "countered";

const MARK_PLACED = "marked";
const MARK_REDIRECTED = "redirected";
const MARK_FIZZLED = "fizzled";

const FORFEIT_REASON_TEXT: Record<ForfeitReason, string> = {
  no_legal_target: "it had no legal target",
  stall: "they never played it",
  excluded: "they never rolled",
  vote: "they were skipped by vote",
  timeout: "they timed out",
};

const OVERRIDE_NOOP_TEXT: Record<OverrideNoopReason, (target: string) => string> = {
  no_previous_round: () => "there's no previous round",
  no_eligible_roller: () => "nobody from the previous round can make tea",
  target_absent: (t) => `${t} isn't in this round`,
  condition_not_met: () => "its condition wasn't met",
  pick_abandoned: () => "the lowest roller never picked who brews",
  pick_pending: () => "the lowest roller hasn't picked yet",
};

function parseCondition(raw: RawTraceStep["condition"]): TraceStepCondition | null {
  if (!raw) return null;
  return {
    firstDie: raw.first_die,
    branch: raw.branch,
    advantageAtOrAbove: raw.advantage_at_or_above,
    disadvantageAtOrBelow: raw.disadvantage_at_or_below,
  };
}

function parseFailedOverrideCondition(raw: RawTraceStep): FailedOverrideCondition | null {
  if (raw.override_reason !== "condition_not_met" || !raw.override_condition) return null;
  return {
    condition: raw.override_condition,
    targetRoll: raw.target_roll ?? null,
    casterRoll: raw.caster_roll ?? null,
  };
}

function parsePairOp(raw: string | null | undefined): RollPairOp | null {
  return raw === "swap" || raw === "min" || raw === "max" ? raw : null;
}

function humanKind(kind: string): string {
  return kind.replace(/_/g, " ");
}

export function formatTraceValue(value: number | string | null): string {
  if (value === null) return "—";
  return String(value);
}

function numeric(value: number | string | null): number | null {
  return typeof value === "number" ? value : null;
}

function playedBy(caster: string, cardName: string): string {
  return cardName ? `${caster} played ${cardName}` : caster;
}

function defaultStepStatus({ step }: { step: ResolutionTraceStep }): StepStatus {
  switch (step.outcome) {
    case "backfired":
      return { label: "backfired", kind: "backfired" };
    case "blocked":
      return { label: "blocked", kind: "blocked" };
    case "no-op":
      return { label: "no effect", kind: "no-op" };
    default:
      return { label: "applied", kind: "applied" };
  }
}

function castRecapPhase(step: ResolutionTraceStep, castPhase: StepCastPhaseLookup): RecapPhaseLabel {
  const phase = step.sourceCast.castId ? castPhase(step.sourceCast.castId) : undefined;
  if (phase) return phase === "reaction" ? "Reaction window" : "Before the roll";
  return step.negated ? "Reaction window" : "Before the roll";
}

function outcomeRecapPhase(): RecapPhaseLabel {
  return "Outcome";
}

function defaultTermForStep(
  ctx: {
    playerId: string;
    step: ResolutionTraceStep;
    cardName: string | null;
    casterName: string | null;
  },
  opts: { forceWarded?: boolean; restOfDay?: boolean; pending?: boolean } = {},
): RollRowTerm | null {
  const { playerId, step, cardName, casterName } = ctx;
  if (step.targetPlayer !== playerId) return null;
  const domain = step.before.type === "roll" || step.before.type === "modifier" ? step.before.type : "status";
  if (domain === "status" && !step.negated) return null;

  const struck: RollRowTerm["struck"] = step.negated
    ? "negated"
    : opts.forceWarded || step.outcome === "blocked"
      ? "warded"
      : null;
  const restOfDay = opts.restOfDay ?? false;
  const from = numeric(step.before.value);
  const to = numeric(step.after.value);
  return {
    displayKind: step.displayKind,
    domain,
    cardName,
    casterName,
    from,
    to,
    delta:
      domain === "modifier" && !struck && !restOfDay && from !== null && to !== null ? to - from : null,
    struck,
    restOfDay,
    pending: opts.pending ?? false,
  };
}

function advantageSentence({
  step,
  detail,
  names: { target, caster, cardName },
  advantage,
}: {
  step: ResolutionTraceStep;
  detail: { kind: "advantage" | "disadvantage" };
  names: StepNames;
  advantage: AdvantageResolution | null;
}): string {
  const lead =
    step.sourceCast.castId !== null && caster
      ? playedBy(caster, cardName)
      : cardName || (detail.kind === "advantage" ? "Advantage" : "Disadvantage");
  if (advantage?.kind === "dice") {
    return `${lead} — ${target} rolled ${advantage.discarded} and ${advantage.kept}, kept ${advantage.kept}`;
  }
  if (advantage?.kind === "cancelled") {
    const other = detail.kind === "advantage" ? "disadvantage" : "advantage";
    return `${lead} — ${target} rolls with ${detail.kind}, but it cancels with ${other}; one die rolled`;
  }
  return `${lead} — ${target} rolls with ${detail.kind}`;
}

function advantageStatus(ctx: {
  step: ResolutionTraceStep;
  advantage: AdvantageResolution | null;
}): StepStatus {
  return ctx.advantage ? { label: "applied", kind: "applied" } : defaultStepStatus(ctx);
}

function modifierSentence({
  step,
  detail,
  names: { target, caster, cardName },
}: {
  step: ResolutionTraceStep;
  detail: { courageToken: boolean };
  names: StepNames;
}): string {
  if (detail.courageToken) {
    const added = Number(step.after.value) - Number(step.before.value);
    return `${target} spent a Courage Token${cardName ? ` (${cardName})` : ""} — +${added} to their roll`;
  }
  return `${playedBy(caster, cardName)} on ${target}`;
}

// ---------------------------------------------------------------------------
// The single step-kind table
// ---------------------------------------------------------------------------

export const TRACE_STEP_KINDS: TraceStepKindTable = {
  advantage: {
    parse: (raw) => ({ kind: "advantage", condition: parseCondition(raw.condition) }),
    sentence: advantageSentence,
    status: advantageStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "3",
  },
  disadvantage: {
    parse: (raw) => ({ kind: "disadvantage", condition: parseCondition(raw.condition) }),
    sentence: advantageSentence,
    status: advantageStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "3",
  },
  conditional_advantage: {
    parse: (raw) => ({ kind: "conditional_advantage", condition: parseCondition(raw.condition) }),
    sentence: ({ detail, names: { target, caster, cardName } }) =>
      detail.condition
        ? `${playedBy(caster, cardName)} — ${target}'s first die was ${detail.condition.firstDie}; neither threshold met, the roll stands`
        : `${playedBy(caster, cardName)} — ${target}'s roll stands`,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "3",
  },
  forced_reroll: {
    parse: () => ({ kind: "forced_reroll" }),
    sentence: ({ names: { target, caster, cardName } }) => `${playedBy(caster, cardName)} — ${target} must reroll`,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "3",
  },
  roll_flip: {
    parse: () => ({ kind: "roll_flip" }),
    sentence: ({ names: { target, caster, cardName } }) => `${playedBy(caster, cardName)} — ${target}'s die is flipped`,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "3",
  },
  roll_swap: {
    parse: () => ({ kind: "roll_swap" }),
    sentence: ({ names: { target, caster, cardName } }) => `${playedBy(caster, cardName)} — ${target}'s die is swapped`,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "3",
  },
  roll_pair_transform: {
    parse: (raw) => ({ kind: "roll_pair_transform", pairOp: parsePairOp(raw.op) }),
    sentence: ({ detail, names: { target, caster, cardName } }) => {
      const played = playedBy(caster, cardName);
      if (detail.pairOp === "min") return `${played} — ${target} takes the lower of the linked pair`;
      if (detail.pairOp === "max") return `${played} — ${target} takes the higher of the linked pair`;
      return `${played} — ${target}'s die is swapped with the linked player`;
    },
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "3",
  },
  fixed_roll: {
    parse: () => ({ kind: "fixed_roll" }),
    sentence: ({ names: { target, caster, cardName } }) => `${playedBy(caster, cardName)} — ${target}'s die is fixed`,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "3",
  },
  dice_tick: {
    parse: (raw) => ({ kind: "dice_tick", die: raw.die ?? null, rolled: raw.rolled ?? null }),
    sentence: ({ detail, names: { target, caster, cardName } }) =>
      detail.rolled != null
        ? `${playedBy(caster, cardName)} — ${target} subtracts ${detail.rolled} from their roll`
        : `${playedBy(caster, cardName)} — ${target} subtracts a die from their roll`,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "3",
    term: (ctx) => defaultTermForStep(ctx, { pending: ctx.detail.rolled === null }),
  },
  flat_modifier: {
    parse: (raw) => ({ kind: "flat_modifier", courageToken: raw.courage_token ?? false }),
    sentence: modifierSentence,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "4a",
  },
  dice_modifier: {
    parse: (raw) => ({ kind: "dice_modifier", courageToken: raw.courage_token ?? false }),
    sentence: modifierSentence,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "4a",
  },
  modifier_multiplier: {
    parse: () => ({ kind: "modifier_multiplier" }),
    sentence: ({ names: { target, caster, cardName } }) => `${playedBy(caster, cardName)} — ${target}'s modifier is multiplied`,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "4a",
  },
  set_modifier: {
    parse: () => ({ kind: "set_modifier" }),
    sentence: ({ names: { target, caster, cardName } }) => `${playedBy(caster, cardName)} — ${target}'s modifier is set`,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "4a",
  },
  lowest_gains_highest_modifier: {
    parse: () => ({ kind: "lowest_gains_highest_modifier" }),
    sentence: ({ names: { target, caster, cardName } }) => `${playedBy(caster, cardName)} — ${target} takes the table's highest modifier`,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "4c",
  },
  persistent_modifier_transfer: {
    parse: (raw) => ({ kind: "persistent_modifier_transfer", restOfDay: raw.rest_of_day ?? false }),
    sentence: ({ names: { target, caster, cardName } }) => `${playedBy(caster, cardName)} — ${target}'s modifier changes for the rest of the day`,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: null,
    term: (ctx) => defaultTermForStep(ctx, { restOfDay: ctx.detail.restOfDay }),
  },
  persistent_modifier_spend: {
    parse: (raw) => ({ kind: "persistent_modifier_spend", restOfDay: raw.rest_of_day ?? false }),
    sentence: ({ names: { target, caster, cardName } }) => `${playedBy(caster, cardName)} — ${target} spends modifier`,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: null,
    term: (ctx) => defaultTermForStep(ctx, { restOfDay: ctx.detail.restOfDay }),
  },
  contested_negate: {
    parse: (raw) => ({ kind: "contested_negate", d20: raw.dc_d20 ?? null, dc: raw.dc ?? null }),
    sentence: ({ detail, names: { target, caster, cardName } }) => {
      const base = `${playedBy(caster, cardName)} to counter ${target}'s effect`;
      if (detail.d20 != null || detail.dc != null) {
        return `${base} (rolled ${formatTraceValue(detail.d20)} vs DC ${formatTraceValue(detail.dc)})`;
      }
      return base;
    },
    status: ({ step }) => {
      if (step.after.type === "status") {
        const v = String(step.after.value ?? "");
        if (v === CONTEST_BACKFIRED) return { label: "backfired", kind: "backfired" };
        if (v === CONTEST_COUNTERED) return { label: "countered", kind: "negated" };
        if (v === CONTEST_NO_EFFECT) return { label: "no effect", kind: "no-op" };
        return { label: v || "applied", kind: "applied" };
      }
      return defaultStepStatus({ step });
    },
    recapPhase: castRecapPhase,
    resolverPhase: "1",
    rendersOwnNegatedSentence: true,
  },
  redirect: {
    parse: () => ({ kind: "redirect" }),
    sentence: ({ names: { target, caster, cardName } }) => `${playedBy(caster, cardName)} — the effect is redirected to ${target}`,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "1",
    term: ({ playerId, step, cardName, casterName }) => {
      if (step.before.value === playerId && step.after.value !== playerId) {
        return {
          displayKind: step.displayKind,
          domain: "status",
          cardName,
          casterName,
          from: null,
          to: null,
          delta: null,
          struck: "redirected",
          restOfDay: false,
          pending: false,
        };
      }
      return null;
    },
  },
  roll_exemption: {
    parse: () => ({ kind: "roll_exemption" }),
    sentence: ({ names: { target, cardName } }) => `${target} skipped their roll — ${cardName || "Roll Exemption"}`,
    status: () => ({ label: "skipped", kind: "applied" }),
    recapPhase: castRecapPhase,
    resolverPhase: "3",
  },
  roll_frozen: {
    parse: () => ({ kind: "roll_frozen" }),
    sentence: ({ names: { target } }) => `${target}'s roll is held by a roll-domain ward — no reroll on replay`,
    status: () => ({ label: "frozen", kind: "no-op" }),
    recapPhase: castRecapPhase,
    resolverPhase: "3",
  },
  warded: {
    parse: (raw) => ({
      kind: "warded",
      wardCastId: raw.ward_cast_id ?? null,
      wardCardName: raw.ward_card_name ?? null,
    }),
    sentence: ({ detail, names: { target, cardName } }) => {
      const wardName = detail.wardCardName ?? "A ward";
      if (!cardName) return `${wardName} wards ${target} — no modifier gained as brewer`;
      return `${wardName} wards ${target} — ${cardName} is blocked`;
    },
    status: defaultStepStatus,
    recapPhase: (step, castPhase) => (step.before.type === "status" ? "Outcome" : castRecapPhase(step, castPhase)),
    resolverPhase: null,
    term: (ctx) => defaultTermForStep(ctx, { forceWarded: true }),
  },
  targeting_skip: {
    parse: () => ({ kind: "targeting_skip" }),
    sentence: ({ names: { target, cardName } }) => `${cardName || "Cloud of Cream"} — ${target} is skipped for highest/lowest-modifier targeting`,
    status: defaultStepStatus,
    recapPhase: outcomeRecapPhase,
    resolverPhase: "5",
  },
  brewer_immunity: {
    parse: (raw) => ({
      kind: "brewer_immunity",
      tier: raw.immunity_tier ?? null,
      skippedCardName: raw.skipped_card_name ?? null,
    }),
    sentence: ({ step, detail, names: { target, cardName } }) => {
      const card = cardName || "Brewer immunity";
      const skipped = detail.skippedCardName;
      switch (detail.tier) {
        case "declared_number":
          return `${card} — ${target} rolled the number declared by ${skipped ?? "a card"} but can't be Tea Maker`;
        case "tea_maker_override":
          return `${card} — ${skipped ?? "the override"} can't make ${target} brew`;
        case "all_immune":
          return step.after.value === "tie"
            ? "Every Participant is immune — immunity gives way to a Tie-Break Reroll"
            : "Every Participant is immune — immunity gives way";
        case "lowest_roller":
        default:
          return `${card} — ${target} rolled lowest but can't be Tea Maker; the next-lowest roll brews`;
      }
    },
    status: defaultStepStatus,
    recapPhase: outcomeRecapPhase,
    resolverPhase: "5",
  },
  earl_transfer: {
    parse: (raw) => ({
      kind: "earl_transfer",
      newEarlPlayerId: raw.new_earl_player_id ?? null,
      forcingCardName: raw.forcing_card_name ?? null,
    }),
    sentence: ({ detail, names: { target, cardName }, displayName }) => {
      const newEarl = detail.newEarlPlayerId ? displayName(detail.newEarlPlayerId) : "";
      return `${cardName || "Earl of Earl Grey"} — ${detail.forcingCardName ?? "a card"} forces tea on ${target}, so the Earl title passes to ${newEarl}`;
    },
    status: defaultStepStatus,
    recapPhase: outcomeRecapPhase,
    resolverPhase: "5",
  },
  named_tea_maker_rolloff: {
    parse: (raw) => ({ kind: "named_tea_maker_rolloff", rolloffOpponents: raw.rolloff_opponent_ids ?? [] }),
    sentence: ({ detail, names: { target, caster, cardName }, displayName }) => {
      const played = playedBy(caster, cardName);
      const opponents = detail.rolloffOpponents.map(displayName);
      return opponents.length > 0
        ? `${played} — ${target} is named Tea Maker, so ${joinNames([target, ...opponents], "")} roll off; the ${opponents.length > 1 ? "lowest" : "lower"} roll brews`
        : `${played} — no effect: there's no second-lowest roller to roll off against`;
    },
    status: defaultStepStatus,
    recapPhase: outcomeRecapPhase,
    resolverPhase: "5",
  },
  brew_debt: {
    parse: () => ({ kind: "brew_debt" }),
    sentence: ({ step, names: { target, cardName } }) =>
      step.after.value === "owes"
        ? `${cardName || "Brew IOU"} — ${target} owes a Brew Debt: they make tea in their next round, no roll`
        : `${cardName || "Brew IOU"} — ${target} pays their Brew Debt and makes tea; nobody rolls`,
    status: defaultStepStatus,
    recapPhase: outcomeRecapPhase,
    resolverPhase: "5",
    traceOnly: true,
  },
  declared_number_tea_maker: {
    parse: () => ({ kind: "declared_number_tea_maker" }),
    sentence: ({ names: { target, cardName } }) => `${cardName || "Declared number"}: ${target} rolled the declared number and brews`,
    status: defaultStepStatus,
    recapPhase: outcomeRecapPhase,
    resolverPhase: "5",
  },
  tea_maker_override: {
    parse: (raw) => ({
      kind: "tea_maker_override",
      overrideReason: raw.override_reason ?? null,
      failedOverrideCondition: parseFailedOverrideCondition(raw),
      pickedBy: raw.picked_by ?? null,
      passedOver: parseLastDripPassedOver(raw.passed_over),
    }),
    sentence: ({ step, detail, names: { target, caster, cardName }, displayName }) => {
      const played = playedBy(caster, cardName);
      const cond = detail.failedOverrideCondition;
      if (cond) {
        const rolls =
          cond.targetRoll != null && cond.casterRoll != null
            ? `: ${target} rolled ${cond.targetRoll}, not lower than ${caster}'s ${cond.casterRoll}`
            : "";
        return `${played} on ${target} — condition not met${rolls}, so it doesn't pick the brewer`;
      }
      const passedOver = passedOverClause(detail.passedOver, displayName);
      if (detail.overrideReason) {
        const why = OVERRIDE_NOOP_TEXT[detail.overrideReason](target);
        return `${played} — no effect: ${why}${passedOver ? ` — ${passedOver}` : ""}`;
      }
      const pickedBy = detail.pickedBy ? displayName(detail.pickedBy) : null;
      if (pickedBy) return `${played} — ${pickedBy}, the lowest roller, picks ${target} to brew`;
      const noGain = String(step.after.value ?? "").includes("no modifier");
      const brews = `brews${noGain ? " (no modifier gain)" : ""}`;
      if (passedOver) return `${played} — ${passedOver}, so it falls to ${target}, who ${brews}`;
      return `${played} — ${target} ${brews}`;
    },
    status: ({ step, detail }) =>
      detail.failedOverrideCondition ? { label: "condition not met", kind: "no-op" } : defaultStepStatus({ step }),
    recapPhase: outcomeRecapPhase,
    resolverPhase: "5",
  },
  compel_cast: {
    parse: (raw) => ({ kind: "compel_cast", compelledPlayerIds: raw.compelled_player_ids ?? [] }),
    sentence: ({ detail, names: { caster, cardName }, displayName }) => {
      const played = playedBy(caster, cardName);
      const compelled = detail.compelledPlayerIds.map(displayName);
      return compelled.length > 0
        ? `${played} — ${joinNames(compelled, "")} must play their card`
        : `${played} — nobody held a card`;
    },
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: null,
  },
  forfeit: {
    parse: (raw) => ({
      kind: "forfeit",
      compelledByCastId: raw.compelled_by ?? null,
      reason: raw.reason ?? null,
    }),
    sentence: ({ detail, names: { target, cardName, compelledBy } }) => {
      const why = detail.reason ? FORFEIT_REASON_TEXT[detail.reason] : null;
      return `${target}'s ${cardName} is forfeited to ${compelledBy}${why ? ` — ${why}` : ""}`;
    },
    status: () => ({ label: "forfeited", kind: "no-op" }),
    recapPhase: castRecapPhase,
    resolverPhase: null,
    omitsCompelledSuffix: true,
  },
  card_heist: {
    parse: (raw) => ({ kind: "card_heist", heistReason: raw.heist_reason ?? null }),
    sentence: ({ step, detail, names: { target, caster, cardName } }) => {
      const played = playedBy(caster, cardName);
      const heistOutcome = String(step.after.value ?? "");
      if (heistOutcome === HEIST_MOVED) return `${played} — ${caster} steals ${target}'s card`;
      if (heistOutcome === HEIST_COUNTERED) return `${played} on ${target} — countered, the card stays with ${target}`;
      if (detail.heistReason === "thief_hand_full") return `${played} on ${target} — fizzled: ${caster}'s hand is full`;
      return `${played} on ${target} — fizzled: ${target} played the card first`;
    },
    status: ({ step }) => {
      const v = String(step.after.value ?? "");
      if (v === HEIST_MOVED) return { label: "moved", kind: "applied" };
      if (v === HEIST_FIZZLED) return { label: "fizzled", kind: "no-op" };
      if (v === HEIST_COUNTERED) return { label: "countered", kind: "negated" };
      return defaultStepStatus({ step });
    },
    recapPhase: outcomeRecapPhase,
    resolverPhase: "6",
  },
  draw_redirect: {
    parse: (raw) => ({ kind: "draw_redirect", redirectTrigger: raw.redirect_trigger ?? null }),
    sentence: ({ step, detail, names: { target, caster, cardName } }) => {
      const played = playedBy(caster, cardName);
      const markOutcome = String(step.after.value ?? "");
      const card = cardName || "Marked for Brew";
      if (markOutcome === MARK_PLACED && detail.redirectTrigger === "next_draw") {
        return `${played} — ${target} is marked: the next card ${target} draws goes to ${caster}`;
      }
      if (markOutcome === MARK_PLACED) {
        return `${played} — ${target} is marked: ${caster} draws the card for ${target}'s next nat 1 or nat 20 within 5 rounds`;
      }
      if (markOutcome === MARK_FIZZLED) {
        return `${card} — fizzled: ${caster} already has a card to draw this round, so ${target} draws their own`;
      }
      return `${card} — ${target} rolled a nat 1 or nat 20, so ${caster} draws the card instead`;
    },
    status: ({ step }) => {
      const v = String(step.after.value ?? "");
      if (v === MARK_PLACED) return { label: "marked", kind: "applied" };
      if (v === MARK_REDIRECTED) return { label: "redirected", kind: "applied" };
      if (v === MARK_FIZZLED) return { label: "fizzled", kind: "no-op" };
      return defaultStepStatus({ step });
    },
    recapPhase: outcomeRecapPhase,
    resolverPhase: "6",
    traceOnly: true,
  },
  copy: {
    parse: () => ({ kind: "copy" }),
    sentence: ({ detail, names: { target, caster, cardName } }) =>
      cardName ? `${playedBy(caster, cardName)} on ${target}` : humanKind(detail.kind),
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: null,
  },
  seize: {
    parse: () => ({ kind: "seize" }),
    sentence: ({ detail, names: { target, caster, cardName } }) =>
      cardName ? `${playedBy(caster, cardName)} on ${target}` : humanKind(detail.kind),
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: null,
  },
};

// ---------------------------------------------------------------------------
// Fallback entry for unrecognised / historical display_kind values
// ---------------------------------------------------------------------------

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

export function isKnownTraceStepKind(kind: string): kind is KnownTraceStepKind {
  return Object.prototype.hasOwnProperty.call(TRACE_STEP_KINDS, kind);
}

function entryForDetail(detail: TraceStepDetail): DynamicStepEntry {
  if (detail.kind === "unknown") return UNKNOWN_STEP_ENTRY as DynamicStepEntry;
  return TRACE_STEP_KINDS[detail.kind] as unknown as DynamicStepEntry;
}

// ---------------------------------------------------------------------------
// Parsing & dispatch functions
// ---------------------------------------------------------------------------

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

export type ApiRecapTraceStep = {
  index: number;
  displayKind: string;
  sourceCast: {
    castId: string | null;
    activeEffectId: string | null;
    cardName: string | null;
    casterPlayerId: string | null;
  };
  targetPlayer: string | null;
  before: { type: string; value?: unknown };
  after: { type: string; value?: unknown };
  outcome: string;
  negated: boolean;
  backfire: boolean;
  extras?: Record<string, unknown> | null;
};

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
