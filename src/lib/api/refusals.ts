import { ApiError } from "./client";

function formatSentence(detail: string | undefined, fallback: string): string {
  const text = (detail ?? "").trim();
  if (!text) return fallback;
  const capitalized = text.charAt(0).toUpperCase() + text.slice(1);
  return /[.!?]$/.test(capitalized) ? capitalized : `${capitalized}.`;
}

// --- Whitelist ---

const WHITELIST_MESSAGES: Record<string, string> = {
  admin_required: "Only an admin can change the whitelist.",
  whitelist_emails_required: "Enter at least one email.",
  whitelist_too_many_emails: "That's too many emails at once (100 at most).",
  whitelist_email_not_found: "That email is no longer on the whitelist.",
};

/** What to show for a whitelist API refusal, or null for anything else (which the caller rethrows). */
export function whitelistFailureMessage(error: unknown): string | null {
  if (!(error instanceof ApiError) || !error.code) return null;
  if (error.code === "whitelist_email_invalid") {
    return formatSentence(error.detail, "Not a valid email.");
  }
  return WHITELIST_MESSAGES[error.code] ?? null;
}

// --- Round Backfill ---

const BACKFILL_REFUSALS = new Set([
  "admin_required_backfill",
  "backfill_too_few_participants",
  "backfill_no_layers",
  "backfill_round_in_progress",
  "backfill_layer_roster_mismatch",
  "backfill_roll_out_of_range",
  "backfill_extra_layer",
  "backfill_layer_still_tied",
]);

/** The sentence the backfill form shows for a known refusal, or null when the error should throw. */
export function backfillFailureMessage(error: unknown): string | null {
  if (!(error instanceof ApiError) || !error.code || !BACKFILL_REFUSALS.has(error.code)) return null;
  const stripped = (error.detail ?? "").replace(/^admin_backfill_round:\s*/, "");
  return formatSentence(stripped, "Could not backfill that round.");
}

// --- Admin Round Deletion ---

const DELETE_ROUND_REFUSALS = new Set([
  "admin_required_delete_round",
  "delete_round_reason_required",
  "round_not_found",
]);

export function deleteRoundFailureMessage(error: unknown): string | null {
  if (!(error instanceof ApiError) || !error.code || !DELETE_ROUND_REFUSALS.has(error.code)) return null;
  return formatSentence(error.detail, "Could not delete that round.");
}

// --- Admin Modifier Adjustment Deletion ---

const DELETE_ADJUSTMENT_FALLBACKS: Record<string, string> = {
  admin_required_delete_adjustment: "Only an admin can delete an adjustment.",
  delete_adjustment_reason_required: "A reason is required.",
  adjustment_not_found: "Adjustment not found.",
};

export function deleteAdjustmentFailureMessage(error: unknown): string | null {
  if (!(error instanceof ApiError) || !error.code || !(error.code in DELETE_ADJUSTMENT_FALLBACKS)) return null;
  return formatSentence(error.detail, DELETE_ADJUSTMENT_FALLBACKS[error.code]!);
}

// --- Settings Modifier Adjustment Logging ---

const LOG_ADJUSTMENT_MESSAGES: Record<string, string> = {
  adjustment_delta_zero: "Enter a non-zero whole number.",
  adjustment_reason_required: "A reason is required.",
  adjustment_target_not_in_room: "That player isn't in today's room.",
};

export function logAdjustmentFailureMessage(error: unknown): string | null {
  if (!(error instanceof ApiError) || !error.code) return null;
  return LOG_ADJUSTMENT_MESSAGES[error.code] ?? null;
}

// --- Admin Spell Card Allocation ---

export type AllocateCardFailure =
  | { kind: "error"; message: string }
  | { kind: "mark_warning"; beneficiaryId: string; message: string };

const ALLOCATE_CONFLICT_CODES = new Set([
  "card_already_held",
  "player_already_holds_card",
  "stale_biscuit_mark_gone",
]);

export function allocateCardFailure(error: unknown): AllocateCardFailure | null {
  if (!(error instanceof ApiError) || !error.code) return null;
  if (ALLOCATE_CONFLICT_CODES.has(error.code)) {
    return {
      kind: "error",
      message: formatSentence(error.detail, "That assignment conflicts with an existing hold."),
    };
  }
  if (error.code === "stale_biscuit_choice_required") {
    return {
      kind: "mark_warning",
      beneficiaryId: error.detail ?? "",
      message: "That player has a live Stale Biscuit mark.",
    };
  }
  return null;
}

// --- Round & Order Predicates ---

const STALE_ROUND_CODES = new Set([
  "round_not_open_for_rolling",
  "not_expected_roller",
  "round_not_open_for_casting",
  "no_open_reaction_window",
  "round_not_open_for_declarations",
  "round_closed_for_late_declare",
  "round_closed_for_proxy_roll",
  "no_pending_swap_decision",
  "no_pending_spell_draw",
  "replay_decision_state",
  "no_pending_spell_die",
  "cast_not_awaiting_target",
  "no_revolt_pick_outstanding",
]);

export function isStaleRoundError(error: unknown): boolean {
  return error instanceof ApiError && !!error.code && STALE_ROUND_CODES.has(error.code);
}

export function isRoundAlreadyActiveError(error: unknown): boolean {
  return error instanceof ApiError && error.code === "round_already_active";
}

export function isCardNotInDeckError(error: unknown): boolean {
  return error instanceof ApiError && error.code === "card_not_in_deck";
}

export function isSkipVoteRefusedError(error: unknown): boolean {
  return (
    error instanceof ApiError &&
    (error.code === "skip_vote_too_early" || error.code === "skip_vote_not_allowed")
  );
}

export function isOrderWindowClosedError(error: unknown): boolean {
  return (
    error instanceof ApiError &&
    (error.code === "order_round_not_open" || error.code === "order_window_closed")
  );
}

// --- Declaration & Spell Action Refusals ---

export type ActionErrorState = { status: "idle" } | { status: "error"; message: string };

export const DEFAULT_SPELL_CAST_ERROR = "Something went wrong casting that card — try again.";
export const DEFAULT_DECLARATION_ERROR = "Something went wrong with that declaration — try again.";

const DECLARATION_REFUSAL_MESSAGES: Record<string, string> = {
  not_present_in_room: "You are not present in this round's room.",
  not_present_in_round_room: "You are not present in this round's room.",
  starter_cannot_withdraw: "The round starter cannot withdraw their own declaration.",
  round_not_found: "Round not found.",
};

const SPELL_CAST_REFUSAL_MESSAGES: Record<string, string> = {
  round_not_found: "Round not found.",
  cast_not_found: "Cast not found.",
  not_round_participant: "You are not a participant in this round.",
  no_held_card: "You are not holding a card.",
  not_an_action_card: "Only Action cards can be cast pre-roll.",
  not_a_reaction_card: "Only Reaction cards can be cast into a reaction window.",
  target_cast_not_found: "The target cast is not in this round.",
  not_cast_caster: "Only the caster can set this cast's target.",
  active_effect_not_found: "Active effect not found.",
  effect_undispellable: "That effect cannot be dispelled.",
  active_effect_not_in_room: "That active effect is not in this room.",
  no_modifier_to_spend: "You have no modifier to spend.",
  spend_amount_required: "A spend amount is required.",
  no_previous_round: "There's no earlier round today, so there's nobody to pick.",
  last_tea_maker_absent: "Whoever made tea last round isn't in this round, so there's nobody to pick.",
  no_valid_target: "There's nobody this card can be used on right now.",
  target_cannot_make_tea: "That player can't be made to make tea, so pick someone else.",
  target_not_rolling: "That player isn't rolling this round, so pick someone else.",
  heist_target_empty_hand: "That player is not holding a card to steal.",
  not_die_target: "Only the affected player can resolve this die.",
  revolt_picker_not_ready: "The dice aren't final yet, so nobody can choose.",
  not_revolt_picker: "Only the lowest roller can choose who makes tea.",
  compelled_cast_required: "A compelled cast must name its target now.",
  invalid_declared_number: "The declared number must be between 1 and 20.",
  target_not_castable_pre_roll: "Cards with this target cannot be cast pre-roll yet.",
  target_not_castable_as_reaction: "Cards with this target cannot be cast as a reaction yet.",
};

/** Why the held card can't be played right now, from the room view's refusal code. */
export function castBlockedMessage(code: string | null): string | null {
  return code === null ? null : (SPELL_CAST_REFUSAL_MESSAGES[code] ?? "You can't play this card right now.");
}

const SPELL_CAST_DETAIL_FALLBACKS: Record<string, string> = {
  die_value_out_of_range: "That total is not possible on these dice.",
  invalid_cast_target: "That is not a valid cast target.",
  cast_choice_required: "A cast choice is required.",
  invalid_invocation: "That is not a valid invocation.",
  held_card_cannot_dispel: "Your held card cannot end that effect.",
  no_courage_token_play: "There is no Courage Token play available.",
};

const ROUND_COMMAND_PREFIXES = [
  "cast_spell_card:",
  "set_spell_cast_target:",
  "end_active_effect:",
  "resolve_pending_spell_die_in_app:",
  "resolve_pending_spell_die_manual:",
  "set_tea_party_revolt_target:",
  "spend_courage_token:",
  "cast_reaction_spell_card:",
  "declare_in:",
  "declare_in_late:",
  "withdraw_declaration:",
] as const;

function stripKnownCommandPrefix(detail: string): string {
  const trimmed = detail.trim();
  for (const prefix of ROUND_COMMAND_PREFIXES) {
    if (trimmed.startsWith(prefix)) {
      return trimmed.slice(prefix.length).trim();
    }
  }
  return trimmed;
}

function formatActionRefusal(
  error: unknown,
  fixedMessages: Record<string, string>,
  detailFallbacks: Record<string, string>,
  fallback: string,
): string {
  if (error instanceof ApiError) {
    if (error.code && error.code in fixedMessages) {
      return fixedMessages[error.code]!;
    }
    if (error.code && error.code in detailFallbacks) {
      return formatSentence(stripKnownCommandPrefix(error.detail ?? ""), detailFallbacks[error.code]!);
    }
    if (error.detail?.trim()) {
      return formatSentence(stripKnownCommandPrefix(error.detail), fallback);
    }
    return fallback;
  }

  if (error instanceof Error) {
    return error.message.trim() || fallback;
  }

  if (error && typeof error === "object" && "message" in error && typeof error.message === "string") {
    return error.message.trim() || fallback;
  }

  return fallback;
}

export function spellCastFailureMessage(error: unknown, fallback = DEFAULT_SPELL_CAST_ERROR): string {
  return formatActionRefusal(error, SPELL_CAST_REFUSAL_MESSAGES, SPELL_CAST_DETAIL_FALLBACKS, fallback);
}

export function declarationFailureMessage(error: unknown, fallback = DEFAULT_DECLARATION_ERROR): string {
  return formatActionRefusal(error, DECLARATION_REFUSAL_MESSAGES, {}, fallback);
}

export function spellCastActionError(
  error: unknown,
  fallback = DEFAULT_SPELL_CAST_ERROR,
): { status: "error"; message: string } {
  return { status: "error", message: spellCastFailureMessage(error, fallback) };
}

export function declarationActionError(
  error: unknown,
  fallback = DEFAULT_DECLARATION_ERROR,
): { status: "error"; message: string } {
  return { status: "error", message: declarationFailureMessage(error, fallback) };
}

export function resolveSpellCastError(error: unknown, onStale?: () => void): ActionErrorState {
  if (isStaleRoundError(error)) {
    onStale?.();
    return { status: "idle" };
  }
  return spellCastActionError(error);
}

export function resolveDeclarationError(error: unknown, onStale?: () => void): ActionErrorState {
  if (isStaleRoundError(error)) {
    onStale?.();
    return { status: "idle" };
  }
  return declarationActionError(error);
}
