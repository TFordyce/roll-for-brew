import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";

export async function setActingAs(
  supabase: SupabaseClient,
  targetPlayerId: string,
  api: () => Pick<ApiClient, "setActingAs"> = () => apiClientFor(supabase),
): Promise<void> {
  await api().setActingAs(targetPlayerId);
}

// Slice 8 (#563, retired at #564): End Test Session calls the C# API only.
// See docs/port/admin-command-bridges.md.
export async function endTestSession(
  supabase: SupabaseClient,
  api: () => Pick<ApiClient, "endTestSession"> = () => apiClientFor(supabase),
): Promise<void> {
  await api().endTestSession();
}
