import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";

export type LayerRoll = {
  playerId: string;
  value: number;
  modifierSnapshot: number;
  discardedValue: number | null;
  enteredByAdmin: boolean;
};

export type CompletedLayer = {
  layer: number;
  rolls: LayerRoll[];
};

type ApiFactory = () => ApiClient;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

export async function submitRoll(supabase: SupabaseClient, roundId: string, api: ApiFactory = defaultApi(supabase)): Promise<number> {
  return (await api().submitRoll(roundId)).value;
}

export async function submitManualRoll(
  supabase: SupabaseClient,
  roundId: string,
  value: number,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().submitManualRoll(roundId, value);
}

export async function submitRollAs(
  supabase: SupabaseClient,
  roundId: string,
  playerId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<number> {
  return (await api().submitRollAs(roundId, playerId)).value;
}

export async function submitManualRollAs(
  supabase: SupabaseClient,
  roundId: string,
  playerId: string,
  value: number,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().submitManualRollAs(roundId, playerId, value);
}

export async function adminProxyRoll(
  supabase: SupabaseClient,
  roundId: string,
  playerId: string,
  value: number,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().adminProxyRoll(roundId, playerId, value);
}


export type TraceStepOutcome = "applied" | "no-op" | "blocked" | "backfired";

export type TraceStepCondition = {
  firstDie: number;
  branch: "advantage" | "disadvantage" | "none";
  advantageAtOrAbove: number;
  disadvantageAtOrBelow: number;
};

export type FailedOverrideCondition = {
  condition: OverrideCondition;
  targetRoll: number | null;
  casterRoll: number | null;
};

export type RollPairOp = "swap" | "min" | "max";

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
  contest: { d20: number | null; dc: number | null } | null;
  ward: { wardCastId: string | null; wardCardName: string | null } | null;
  restOfDay: boolean;
  pairOp: RollPairOp | null;
  condition: TraceStepCondition | null;
  diceTick: { die: number | null; rolled: number } | null;
  compel: {
    compelledPlayerIds: string[];
    compelledByCastId: string | null;
    reason: ForfeitReason | null;
  } | null;
  heistReason: HeistFizzleReason | null;
  redirectTrigger: DrawRedirectTrigger | null;
  overrideReason: OverrideNoopReason | null;
  failedOverrideCondition: FailedOverrideCondition | null;
  immunity: { tier: ImmunityTier; skippedCardName: string | null } | null;
  pickedBy: string | null;
  earlTransfer: { newEarlPlayerId: string; forcingCardName: string | null } | null;
  rolloffOpponents: string[];
  passedOver: LastDripPassedOver[];
  courageToken: boolean;
};

export type OverrideCondition = "target_below_caster";

export type ImmunityTier = "declared_number" | "tea_maker_override" | "lowest_roller" | "all_immune";

export type ForfeitReason = "no_legal_target" | "stall" | "excluded" | "vote" | "timeout";

export type LastDripPassedOverReason = "absent" | "roll_exempt";

export type LastDripPassedOver = { playerId: string; reason: LastDripPassedOverReason };

export type RawLastDripPassedOver = { player_id: string; reason: LastDripPassedOverReason };

export function parseLastDripPassedOver(raw: RawLastDripPassedOver[] | null | undefined): LastDripPassedOver[] {
  return (raw ?? []).map((p) => ({ playerId: p.player_id, reason: p.reason }));
}

export type LastDripPreview = {
  targetPlayerId: string | null;
  reason: "no_previous_round" | "no_eligible_roller" | null;
  passedOver: LastDripPassedOver[];
};

export type HeistFizzleReason = "victim_played_first" | "thief_hand_full";

export type DrawRedirectTrigger = "next_crit" | "next_draw";

export type OverrideNoopReason =
  | "no_previous_round"
  | "no_eligible_roller"
  | "target_absent"
  | "condition_not_met"
  | "pick_abandoned"
  | "pick_pending";

type RawTraceStep = {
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

function parseTraceStepDetail(raw: RawTraceStep): TraceStepDetail {
  switch (raw.display_kind) {
    case "advantage":
      return { kind: "advantage", condition: parseCondition(raw.condition) };
    case "disadvantage":
      return { kind: "disadvantage", condition: parseCondition(raw.condition) };
    case "conditional_advantage":
      return { kind: "conditional_advantage", condition: parseCondition(raw.condition) };
    case "forced_reroll":
      return { kind: "forced_reroll" };
    case "roll_flip":
      return { kind: "roll_flip" };
    case "roll_swap":
      return { kind: "roll_swap" };
    case "roll_pair_transform":
      return { kind: "roll_pair_transform", pairOp: parsePairOp(raw.op) };
    case "fixed_roll":
      return { kind: "fixed_roll" };
    case "dice_tick":
      return { kind: "dice_tick", die: raw.die ?? null, rolled: raw.rolled ?? null };
    case "flat_modifier":
      return { kind: "flat_modifier", courageToken: raw.courage_token ?? false };
    case "dice_modifier":
      return { kind: "dice_modifier", courageToken: raw.courage_token ?? false };
    case "modifier_multiplier":
      return { kind: "modifier_multiplier" };
    case "set_modifier":
      return { kind: "set_modifier" };
    case "lowest_gains_highest_modifier":
      return { kind: "lowest_gains_highest_modifier" };
    case "persistent_modifier_transfer":
      return { kind: "persistent_modifier_transfer", restOfDay: raw.rest_of_day ?? false };
    case "persistent_modifier_spend":
      return { kind: "persistent_modifier_spend", restOfDay: raw.rest_of_day ?? false };
    case "contested_negate":
      return { kind: "contested_negate", d20: raw.dc_d20 ?? null, dc: raw.dc ?? null };
    case "redirect":
      return { kind: "redirect" };
    case "roll_exemption":
      return { kind: "roll_exemption" };
    case "roll_frozen":
      return { kind: "roll_frozen" };
    case "warded":
      return {
        kind: "warded",
        wardCastId: raw.ward_cast_id ?? null,
        wardCardName: raw.ward_card_name ?? null,
      };
    case "targeting_skip":
      return { kind: "targeting_skip" };
    case "brewer_immunity":
      return {
        kind: "brewer_immunity",
        tier: raw.immunity_tier ?? null,
        skippedCardName: raw.skipped_card_name ?? null,
      };
    case "earl_transfer":
      return {
        kind: "earl_transfer",
        newEarlPlayerId: raw.new_earl_player_id ?? null,
        forcingCardName: raw.forcing_card_name ?? null,
      };
    case "named_tea_maker_rolloff":
      return { kind: "named_tea_maker_rolloff", rolloffOpponents: raw.rolloff_opponent_ids ?? [] };
    case "brew_debt":
      return { kind: "brew_debt" };
    case "declared_number_tea_maker":
      return { kind: "declared_number_tea_maker" };
    case "tea_maker_override":
      return {
        kind: "tea_maker_override",
        overrideReason: raw.override_reason ?? null,
        failedOverrideCondition: parseFailedOverrideCondition(raw),
        pickedBy: raw.picked_by ?? null,
        passedOver: parseLastDripPassedOver(raw.passed_over),
      };
    case "compel_cast":
      return { kind: "compel_cast", compelledPlayerIds: raw.compelled_player_ids ?? [] };
    case "forfeit":
      return {
        kind: "forfeit",
        compelledByCastId: raw.compelled_by ?? null,
        reason: raw.reason ?? null,
      };
    case "card_heist":
      return { kind: "card_heist", heistReason: raw.heist_reason ?? null };
    case "draw_redirect":
      return { kind: "draw_redirect", redirectTrigger: raw.redirect_trigger ?? null };
    case "copy":
      return { kind: "copy" };
    case "seize":
      return { kind: "seize" };
    default:
      return { kind: "unknown", rawKind: raw.display_kind };
  }
}

function toTraceStep(raw: RawTraceStep): ResolutionTraceStep {
  const detail = parseTraceStepDetail(raw);
  return {
    index: raw.index,
    displayKind: raw.display_kind,
    detail,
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
    contest:
      detail.kind === "contested_negate" && (detail.d20 != null || detail.dc != null)
        ? { d20: detail.d20, dc: detail.dc }
        : null,
    ward:
      detail.kind === "warded" && (detail.wardCastId != null || detail.wardCardName != null)
        ? { wardCastId: detail.wardCastId, wardCardName: detail.wardCardName }
        : null,
    restOfDay:
      (detail.kind === "persistent_modifier_transfer" || detail.kind === "persistent_modifier_spend") &&
      detail.restOfDay,
    pairOp: detail.kind === "roll_pair_transform" ? detail.pairOp : null,
    condition:
      detail.kind === "advantage" || detail.kind === "disadvantage" || detail.kind === "conditional_advantage"
        ? detail.condition
        : null,
    diceTick:
      detail.kind === "dice_tick" && detail.rolled != null
        ? { die: detail.die, rolled: detail.rolled }
        : null,
    compel:
      detail.kind === "compel_cast"
        ? { compelledPlayerIds: detail.compelledPlayerIds, compelledByCastId: null, reason: null }
        : detail.kind === "forfeit"
          ? { compelledPlayerIds: [], compelledByCastId: detail.compelledByCastId, reason: detail.reason }
          : null,
    heistReason: detail.kind === "card_heist" ? detail.heistReason : null,
    redirectTrigger: detail.kind === "draw_redirect" ? detail.redirectTrigger : null,
    overrideReason: detail.kind === "tea_maker_override" ? detail.overrideReason : null,
    failedOverrideCondition: detail.kind === "tea_maker_override" ? detail.failedOverrideCondition : null,
    immunity:
      detail.kind === "brewer_immunity" && detail.tier
        ? { tier: detail.tier, skippedCardName: detail.skippedCardName }
        : null,
    pickedBy: detail.kind === "tea_maker_override" ? detail.pickedBy : null,
    earlTransfer:
      detail.kind === "earl_transfer" && detail.newEarlPlayerId
        ? { newEarlPlayerId: detail.newEarlPlayerId, forcingCardName: detail.forcingCardName }
        : null,
    rolloffOpponents: detail.kind === "named_tea_maker_rolloff" ? detail.rolloffOpponents : [],
    passedOver: detail.kind === "tea_maker_override" ? detail.passedOver : [],
    courageToken:
      (detail.kind === "flat_modifier" || detail.kind === "dice_modifier") && detail.courageToken,
  };
}

export function parseResolutionTrace(raw: unknown): ResolutionTraceStep[] {
  if (!Array.isArray(raw)) return [];
  return (raw as RawTraceStep[]).map(toTraceStep);
}
