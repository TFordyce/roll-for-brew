import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";

export type RateableRound = {
  roundId: string;
  brewerDisplayName: string | null;
  brewerEmail: string;
  resolvedAt: string;
  myScore: number | null;
};

// The Filler slice (#566, retired at #662): brew ratings call the C# API only.
export async function submitBrewRating(
  supabase: SupabaseClient,
  roundId: string,
  score: number,
  api: () => Pick<ApiClient, "submitBrewRating"> = () => apiClientFor(supabase),
): Promise<string> {
  return (await api().submitBrewRating(roundId, score)).id;
}

export async function withdrawBrewRating(
  supabase: SupabaseClient,
  roundId: string,
  api: () => Pick<ApiClient, "withdrawBrewRating"> = () => apiClientFor(supabase),
): Promise<void> {
  await api().withdrawBrewRating(roundId);
}
