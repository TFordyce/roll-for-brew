import type { SupabaseClient } from "@supabase/supabase-js";

export async function getExpectedLayerRollerIds(
  supabase: SupabaseClient,
  roundId: string,
  layer: number,
): Promise<Set<string>> {
  const { data, error } = await supabase.rpc("get_expected_layer_roller_ids", {
    p_round_id: roundId,
    p_layer: layer,
  });
  if (error) throw error;

  const rows = (data ?? []) as { player_id: string }[];
  return new Set(rows.map((row) => row.player_id));
}

export async function getCurrentLayerRollerIds(
  supabase: SupabaseClient,
  roundId: string,
): Promise<Set<string>> {
  const { data, error } = await supabase.rpc("get_current_layer_roller_ids", {
    p_round_id: roundId,
  });
  if (error) throw error;

  const rows = (data ?? []) as { player_id: string }[];
  return new Set(rows.map((row) => row.player_id));
}
