import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, apiClientFor, type ApiClient } from "@/lib/api/client";
import { unwrapJoinedPlayer } from "./playerRow";
import { useApiForRound } from "./rounds";

export type AdminRoundListing = {
  id: string;
  roomId: string;
  roomDate: string;
  status: "open" | "closed" | "resolved" | "cancelled";
  startedAt: string;
  startedByDisplayName: string | null;
  startedByEmail: string;
  brewerDisplayName: string | null;
  brewerEmail: string | null;
  cupsMade: number | null;
};

export async function listRecentRounds(supabase: SupabaseClient, limit = 50): Promise<AdminRoundListing[]> {
  const { data, error } = await supabase
    .from("rounds")
    .select(
      `id, room_id, status, started_at, cups_made,
       room:rooms(date),
       started_by_player:players!rounds_started_by_fkey(display_name, email),
       brewer:players!rounds_brewer_id_fkey(display_name, email)`,
    )
    .order("started_at", { ascending: false })
    .limit(limit);

  if (error) throw error;

  return (data ?? []).map((row) => {
    const room = unwrapJoinedPlayer(row.room as { date: string } | { date: string }[] | null);
    const startedBy = unwrapJoinedPlayer(row.started_by_player);
    const brewer = unwrapJoinedPlayer(row.brewer);
    return {
      id: row.id as string,
      roomId: row.room_id as string,
      roomDate: room?.date ?? "",
      status: row.status as AdminRoundListing["status"],
      startedAt: row.started_at as string,
      startedByDisplayName: startedBy?.display_name ?? null,
      startedByEmail: startedBy?.email ?? "",
      brewerDisplayName: brewer?.display_name ?? null,
      brewerEmail: brewer?.email ?? null,
      cupsMade: (row.cups_made as number | null) ?? null,
    };
  });
}

const SQL_STATE: Record<string, string> = {
  admin_required_delete_round: "RFB16",
  delete_round_reason_required: "RFB17",
  round_not_found: "RFB18",
};

// Slice 8 (#563): Admin Round Deletion goes to the API when its flag is on for the round's room
// (`useApiForRound`, so the Test Room row switches only the Test Room). An API refusal is rethrown
// in the `.rpc` error's shape so `deleteRoundAction` reads either. Flags:
// docs/port/admin-command-bridges.md.
export async function adminDeleteRound(
  supabase: SupabaseClient,
  roundId: string,
  reason: string,
  api: () => ApiClient = () => apiClientFor(supabase),
): Promise<void> {
  if (await useApiForRound(supabase, "adminDeleteRound", roundId)) {
    try {
      await api().adminDeleteRound(roundId, reason);
      return;
    } catch (error) {
      if (error instanceof ApiError && error.code && SQL_STATE[error.code]) {
        throw { code: SQL_STATE[error.code], message: error.detail ?? "", details: error.detail ?? "" };
      }
      throw error;
    }
  }
  const { error } = await supabase.rpc("admin_delete_round", { p_round_id: roundId, p_reason: reason });
  if (error) throw error;
}
