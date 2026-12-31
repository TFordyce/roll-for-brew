import type { LastDripPassedOver, RawLastDripPassedOver } from "@/lib/game/lastDrip";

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

export type RolloffRoll = { playerId: string; value: number };

export type TeaMakerRolloffPick = "roll" | "modifier" | "bonus" | "chooser" | "number" | "swap_highest" | "swap_lowest";

export type TeaMakerRolloffRolls = { pick: TeaMakerRolloffPick; rolls: RolloffRoll[] };

export type SwapRolloffRolls = { end: "high" | "low"; rolls: RolloffRoll[] };

export type RawTeaMakerRolloff = {
  pick: TeaMakerRolloffPick;
  layer: number;
  rolls: { player_id: string; value: number }[];
};

export type RawSwapRolloff = {
  end: "high" | "low";
  layer: number;
  rolls: { player_id: string; value: number }[];
};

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
  | { kind: "roll_swap"; rolloffs: SwapRolloffRolls[] }
  | { kind: "roll_pair_transform"; pairOp: RollPairOp | null }
  | { kind: "fixed_roll" }
  | { kind: "dice_tick"; die: number | null; rolled: number | null }
  | { kind: "flat_modifier"; courageToken: boolean }
  | { kind: "dice_modifier"; courageToken: boolean }
  | { kind: "modifier_multiplier" }
  | { kind: "set_modifier" }
  | { kind: "lowest_gains_highest_modifier"; rolloffs: TeaMakerRolloffRolls[] }
  | { kind: "persistent_modifier_transfer"; restOfDay: boolean; rolloffs: TeaMakerRolloffRolls[] }
  | { kind: "persistent_modifier_spend"; restOfDay: boolean }
  | { kind: "contested_negate"; d20: number | null; dc: number | null }
  | { kind: "redirect" }
  | { kind: "roll_exemption" }
  | { kind: "roll_frozen" }
  | { kind: "warded"; wardCastId: string | null; wardCardName: string | null }
  | { kind: "targeting_skip" }
  | { kind: "brewer_immunity"; tier: ImmunityTier | null; skippedCardName: string | null }
  | { kind: "earl_transfer"; newEarlPlayerId: string | null; forcingCardName: string | null }
  | { kind: "named_tea_maker_rolloff"; rolloffOpponents: string[]; earlOpponent: string | null }
  | { kind: "brew_debt" }
  | { kind: "declared_number_tea_maker"; rolloffs: TeaMakerRolloffRolls[] }
  | {
      kind: "tea_maker_override";
      overrideReason: OverrideNoopReason | null;
      failedOverrideCondition: FailedOverrideCondition | null;
      pickedBy: string | null;
      passedOver: LastDripPassedOver[];
      rolloffs: TeaMakerRolloffRolls[];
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
  earl_opponent_id?: string | null;
  passed_over?: RawLastDripPassedOver[] | null;
  courage_token?: boolean;
  swap_rolloffs?: RawSwapRolloff[] | null;
  tea_maker_rolloffs?: RawTeaMakerRolloff[] | null;
};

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
