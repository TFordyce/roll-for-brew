import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";

export type LayerRollers = { expectedIds: Set<string>; rolledIds: Set<string> };

/** Who a Layer waits on, and who has rolled it, from the API's layer readiness (#663). */
export async function getLayerRollers(
  supabase: SupabaseClient,
  roundId: string,
  layer: number,
  api: () => ApiClient = () => apiClientFor(supabase),
): Promise<LayerRollers> {
  const res = await api().getLayerRollers(roundId, layer);
  return { expectedIds: new Set(res.expectedRollerIds), rolledIds: new Set(res.rolledIds) };
}
