import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, apiClientFor, type ApiClient } from "@/lib/api/client";

export type BackfillRollEntry = { playerId: string; value: number };
export type BackfillLayer = BackfillRollEntry[];

export async function getTodaysModifiers(
  supabase: SupabaseClient,
  playerIds: string[],
  api: () => ApiClient = () => apiClientFor(supabase),
): Promise<Record<string, number>> {
  if (playerIds.length === 0) return {};

  const rows = await api().getTodaysModifiers(playerIds);
  return Object.fromEntries(rows.map((row) => [row.playerId, Number(row.modifier)]));
}

export async function adminBackfillRound(
  supabase: SupabaseClient,
  participantIds: string[],
  layers: BackfillLayer[],
  api: () => ApiClient = () => apiClientFor(supabase),
): Promise<string> {
  return (await api().adminBackfillRound(participantIds, layers)).roundId;
}

// The API's problem codes for a refused backfill.
const KNOWN_REFUSALS = new Set([
  "admin_required_backfill",
  "backfill_too_few_participants",
  "backfill_no_layers",
  "backfill_round_in_progress",
  "backfill_layer_roster_mismatch",
  "backfill_roll_out_of_range",
  "backfill_extra_layer",
  "backfill_layer_still_tied",
]);

/** The sentence the form shows for a known refusal, or null when the error should throw. */
export function backfillFailureMessage(error: unknown): string | null {
  const code = (error as { code?: string } | null)?.code;
  if (!code || !KNOWN_REFUSALS.has(code)) return null;
  const raw = (error instanceof ApiError ? error.detail : (error as { message?: string }).message) ?? "";
  const message = raw.replace(/^admin_backfill_round:\s*/, "");
  return message ? message.charAt(0).toUpperCase() + message.slice(1) + "." : "Could not backfill that round.";
}
