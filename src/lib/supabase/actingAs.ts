import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";
import { isPortEnabled } from "@/lib/api/portFlags";

export async function getActingAsPlayerId(
  supabase: SupabaseClient,
  api: () => Pick<ApiClient, "getActingAs"> = () => apiClientFor(supabase),
): Promise<string | null> {
  if (await isPortEnabled(supabase, "getActingAs")) {
    return (await api().getActingAs()).actingAsPlayerId ?? null;
  }
  const { data, error } = await supabase.rpc("get_acting_as");
  if (error) throw error;
  return (data as string | null) ?? null;
}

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
