import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";

export async function confirmRoundReplay(
  supabase: SupabaseClient,
  roundId: string,
  api: () => ApiClient = () => apiClientFor(supabase),
): Promise<void> {
  await api().confirmRoundReplay(roundId);
}

export async function declineRoundReplay(
  supabase: SupabaseClient,
  roundId: string,
  api: () => ApiClient = () => apiClientFor(supabase),
): Promise<void> {
  await api().declineRoundReplay(roundId);
}
