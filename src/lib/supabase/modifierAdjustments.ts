import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";
import { withSqlStates } from "@/lib/api/sqlState";

// The Filler slice (#567, retired at #662): every modifier adjustment command and read calls the C# API only.
// A refusal the callers switch on comes back as its old SQLSTATE (RFB10-21). The contract types an int as
// number | string, so the reads coerce them.

export type ModifierAdjustment = {
  id: string;
  targetPlayerId: string;
  targetDisplayName: string | null;
  targetEmail: string;
  actorPlayerId: string;
  actorDisplayName: string | null;
  actorEmail: string;
  delta: number;
  reason: string;
  createdAt: string;
};

const LOG_SQL_STATE: Record<string, string> = {
  adjustment_delta_zero: "RFB10",
  adjustment_reason_required: "RFB11",
  adjustment_target_not_in_room: "RFB12",
};

const ADMIN_DELETE_SQL_STATE: Record<string, string> = {
  admin_required_delete_adjustment: "RFB19",
  delete_adjustment_reason_required: "RFB20",
  adjustment_not_found: "RFB21",
};

const ADMIN_DELETE_MESSAGE: Record<string, string> = {
  RFB19: "only an admin can delete an adjustment",
  RFB20: "a reason is required",
  RFB21: "adjustment not found",
};

export async function logModifierAdjustment(
  supabase: SupabaseClient,
  targetPlayerId: string,
  delta: number,
  reason: string,
  api: () => Pick<ApiClient, "logModifierAdjustment"> = () => apiClientFor(supabase),
): Promise<string> {
  return (await withSqlStates(() => api().logModifierAdjustment(targetPlayerId, delta, reason), LOG_SQL_STATE)).id;
}

export async function deleteModifierAdjustment(
  supabase: SupabaseClient,
  adjustmentId: string,
  api: () => Pick<ApiClient, "deleteModifierAdjustment"> = () => apiClientFor(supabase),
): Promise<void> {
  await api().deleteModifierAdjustment(adjustmentId);
}

export type AdminModifierAdjustmentListing = {
  id: string;
  roomId: string;
  roomDate: string;
  targetDisplayName: string | null;
  targetEmail: string;
  actorDisplayName: string | null;
  actorEmail: string;
  delta: number;
  reason: string;
  createdAt: string;
};

export async function listRecentModifierAdjustments(
  supabase: SupabaseClient,
  limit = 50,
  api: () => Pick<ApiClient, "listRecentModifierAdjustments"> = () => apiClientFor(supabase),
): Promise<AdminModifierAdjustmentListing[]> {
  return (await api().listRecentModifierAdjustments(limit)).map((row) => ({ ...row, delta: Number(row.delta) }));
}

export async function adminDeleteModifierAdjustment(
  supabase: SupabaseClient,
  adjustmentId: string,
  reason: string,
  api: () => Pick<ApiClient, "adminDeleteModifierAdjustment"> = () => apiClientFor(supabase),
): Promise<void> {
  await withSqlStates(
    () => api().adminDeleteModifierAdjustment(adjustmentId, reason),
    ADMIN_DELETE_SQL_STATE,
    ADMIN_DELETE_MESSAGE,
  );
}

export type ModifierBreakdown = {
  cupsMade: number;
  adjustments: number;
  spellEffects: number;
};

export async function getModifierBreakdown(
  supabase: SupabaseClient,
  playerId: string,
  roomId: string,
  api: () => Pick<ApiClient, "getModifierBreakdown"> = () => apiClientFor(supabase),
): Promise<ModifierBreakdown> {
  const row = await api().getModifierBreakdown(roomId, playerId);
  return { cupsMade: Number(row.cupsMade), adjustments: Number(row.adjustments), spellEffects: Number(row.spellEffects) };
}

export async function getTodaysModifierAdjustments(
  supabase: SupabaseClient,
  roomId: string,
  api: () => Pick<ApiClient, "getRoomModifierAdjustments"> = () => apiClientFor(supabase),
): Promise<ModifierAdjustment[]> {
  return (await api().getRoomModifierAdjustments(roomId)).map((row) => ({ ...row, delta: Number(row.delta) }));
}
