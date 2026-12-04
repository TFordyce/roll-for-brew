import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, apiClientFor, type ApiClient } from "@/lib/api/client";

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

export async function listRecentRounds(
  supabase: SupabaseClient,
  limit = 50,
  api: () => ApiClient = () => apiClientFor(supabase),
): Promise<AdminRoundListing[]> {
  const rows = await api().listRecentRounds(limit);
  return rows.map((row) => ({
    id: row.id,
    roomId: row.roomId,
    roomDate: row.roomDate ?? "",
    status: row.status as AdminRoundListing["status"],
    startedAt: row.startedAt,
    startedByDisplayName: row.startedByDisplayName,
    startedByEmail: row.startedByEmail,
    brewerDisplayName: row.brewerDisplayName,
    brewerEmail: row.brewerEmail,
    cupsMade: row.cupsMade === null ? null : Number(row.cupsMade),
  }));
}

const SQL_STATE: Record<string, string> = {
  admin_required_delete_round: "RFB16",
  delete_round_reason_required: "RFB17",
  round_not_found: "RFB18",
};

// Slice 8 (#563, retired at #564): Admin Round Deletion calls the C# API only. An API refusal is
// rethrown in the `.rpc` error's old shape, which `deleteRoundAction` still reads. See
// docs/port/admin-command-bridges.md.
export async function adminDeleteRound(
  supabase: SupabaseClient,
  roundId: string,
  reason: string,
  api: () => ApiClient = () => apiClientFor(supabase),
): Promise<void> {
  try {
    await api().adminDeleteRound(roundId, reason);
  } catch (error) {
    if (error instanceof ApiError && error.code && SQL_STATE[error.code]) {
      throw { code: SQL_STATE[error.code], message: error.detail ?? "", details: error.detail ?? "" };
    }
    throw error;
  }
}
