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
