import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";

// The Filler slice (#566, retired at #662): spell card ratings call the C# API only.
export async function rateSpellCard(
  supabase: SupabaseClient,
  cardId: string,
  score: number,
  api: () => Pick<ApiClient, "rateSpellCard"> = () => apiClientFor(supabase),
): Promise<string> {
  return (await api().rateSpellCard(cardId, score)).id;
}

export async function withdrawSpellCardRating(
  supabase: SupabaseClient,
  cardId: string,
  api: () => Pick<ApiClient, "withdrawSpellCardRating"> = () => apiClientFor(supabase),
): Promise<void> {
  await api().withdrawSpellCardRating(cardId);
}
