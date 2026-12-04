import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";

export type RollInputMode = "in_app_only" | "manual_only" | "both";

export const ROLL_INPUT_MODES: RollInputMode[] = ["in_app_only", "manual_only", "both"];

const DEFAULT_ROLL_INPUT_MODE: RollInputMode = "in_app_only";

type ApiFactory = () => Pick<ApiClient, "getMySettings" | "setMySettings">;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

/** The signed-in player's own roll input mode. Settings are only ever the caller's own (#663). */
export async function getRollInputMode(
  supabase: SupabaseClient,
  api: ApiFactory = defaultApi(supabase),
): Promise<RollInputMode> {
  return ((await api().getMySettings()).rollInputMode as RollInputMode | null) ?? DEFAULT_ROLL_INPUT_MODE;
}

export async function setRollInputMode(
  supabase: SupabaseClient,
  mode: RollInputMode,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().setMySettings(mode);
}
