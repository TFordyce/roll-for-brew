import { joinNames } from "@/lib/game/displayName";
import { parseLastDripPassedOver, passedOverClause } from "@/lib/game/lastDrip";
import type {
  AdvantageResolution,
  FailedOverrideCondition,
  ForfeitReason,
  KnownTraceStepKind,
  OverrideNoopReason,
  RawTraceStep,
  RecapPhaseLabel,
  ResolutionTraceStep,
  RollPairOp,
  RollRowTerm,
  StepCastPhaseLookup,
  StepNames,
  StepStatus,
  RolloffRoll,
  SwapRolloffRolls,
  TeaMakerRolloffRolls,
  TraceStepCondition,
  TraceStepKindTable,
} from "./traceStepTypes";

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

function parseRolloffRolls(raw: { player_id: string; value: number }[]): RolloffRoll[] {
  return raw.map((roll) => ({ playerId: roll.player_id, value: roll.value }));
}

function parseSwapRolloffs(raw: RawTraceStep["swap_rolloffs"]): SwapRolloffRolls[] {
  return (raw ?? []).map((r) => ({ end: r.end, rolls: parseRolloffRolls(r.rolls) }));
}

function parseTeaMakerRolloffs(raw: RawTraceStep["tea_maker_rolloffs"]): TeaMakerRolloffRolls[] {
  return (raw ?? []).map((r) => ({ pick: r.pick, rolls: parseRolloffRolls(r.rolls) }));
}

function rolloffClause(
  tiedFor: string,
  rolloffs: { rolls: RolloffRoll[] }[],
  displayName: (playerId: string) => string,
): string {
  if (rolloffs.length === 0) return "";
  const rolls = rolloffs
    .map((r) => joinNames(r.rolls.map((roll) => `${displayName(roll.playerId)} (${roll.value})`), ""))
    .join(", then ");
  return `tied for ${tiedFor}, ${rolls} rolled off; `;
}

export function humanKind(kind: string): string {
  return kind.replace(/_/g, " ");
}

export function formatTraceValue(value: number | string | null): string {
  if (value === null) return "—";
  return String(value);
}

function numeric(value: number | string | null): number | null {
  return typeof value === "number" ? value : null;
}

export function playedBy(caster: string, cardName: string): string {
  return cardName ? `${caster} played ${cardName}` : caster;
}

export function defaultStepStatus({ step }: { step: ResolutionTraceStep }): StepStatus {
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

export function castRecapPhase(step: ResolutionTraceStep, castPhase: StepCastPhaseLookup): RecapPhaseLabel {
  const phase = step.sourceCast.castId ? castPhase(step.sourceCast.castId) : undefined;
  if (phase) return phase === "reaction" ? "Reaction window" : "Before the roll";
  return step.negated ? "Reaction window" : "Before the roll";
}

function outcomeRecapPhase(): RecapPhaseLabel {
  return "Outcome";
}

export function defaultTermForStep(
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
    parse: (raw) => ({ kind: "roll_swap", rolloffs: parseSwapRolloffs(raw.swap_rolloffs) }),
    sentence: ({ detail, names: { target, caster, cardName }, displayName }) =>
      `${playedBy(caster, cardName)} — ${rolloffClause(detail.rolloffs[0]?.end === "low" ? "lowest" : "highest", detail.rolloffs, displayName)}${target}'s die is swapped`,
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
    parse: (raw) => ({ kind: "lowest_gains_highest_modifier", rolloffs: parseTeaMakerRolloffs(raw.tea_maker_rolloffs) }),
    sentence: ({ detail, names: { target, caster, cardName }, displayName }) =>
      `${playedBy(caster, cardName)} — ${rolloffClause("lowest", detail.rolloffs, displayName)}${target} adds the table's highest modifier`,
    status: defaultStepStatus,
    recapPhase: castRecapPhase,
    resolverPhase: "4a",
  },
  persistent_modifier_transfer: {
    parse: (raw) => ({
      kind: "persistent_modifier_transfer",
      restOfDay: raw.rest_of_day ?? false,
      rolloffs: parseTeaMakerRolloffs(raw.tea_maker_rolloffs),
    }),
    sentence: ({ detail, names: { target, caster, cardName }, displayName }) =>
      `${playedBy(caster, cardName)} — ${rolloffClause(
        detail.rolloffs[0]?.pick === "swap_lowest" ? "lowest modifier" : "highest modifier",
        detail.rolloffs,
        displayName,
      )}${target}'s modifier changes ${detail.restOfDay ? "for the rest of the day" : "this round"}`,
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
    parse: (raw) => ({ kind: "named_tea_maker_rolloff", rolloffOpponents: raw.rolloff_opponent_ids ?? [], earlOpponent: raw.earl_opponent_id ?? null }),
    sentence: ({ detail, names: { target, caster, cardName }, displayName }) => {
      const played = playedBy(caster, cardName);
      const opponents = detail.rolloffOpponents.map(displayName);
      return opponents.length > 0
        ? `${played} — ${target} is named Tea Maker, so ${joinNames([target, ...opponents], "")} roll off; the ${opponents.length > 1 ? "lowest" : "lower"} roll brews${
            detail.earlOpponent ? `. If ${displayName(detail.earlOpponent)} does, the Earl title passes to ${target}` : ""
          }`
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
    parse: (raw) => ({ kind: "declared_number_tea_maker", rolloffs: parseTeaMakerRolloffs(raw.tea_maker_rolloffs) }),
    sentence: ({ detail, names: { target, cardName }, displayName }) =>
      `${cardName || "Declared number"}: ${rolloffClause("the declared number", detail.rolloffs, displayName)}${target} rolled the declared number and brews`,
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
      rolloffs: parseTeaMakerRolloffs(raw.tea_maker_rolloffs),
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
      if (pickedBy) return `${played} — ${rolloffClause("lowest", detail.rolloffs, displayName)}${pickedBy}, the lowest roller, picks ${target} to brew`;
      const noGain = String(step.after.value ?? "").includes("no modifier");
      const brews = `brews${noGain ? " (no modifier gain)" : ""}`;
      if (passedOver) return `${played} — ${passedOver}, so it falls to ${target}, who ${brews}`;
      const tiedFor = detail.rolloffs[0]?.pick === "modifier" ? "highest modifier" : "highest";
      return `${played} — ${rolloffClause(tiedFor, detail.rolloffs, displayName)}${target} ${brews}`;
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

export function isKnownTraceStepKind(kind: string): kind is KnownTraceStepKind {
  return Object.prototype.hasOwnProperty.call(TRACE_STEP_KINDS, kind);
}
