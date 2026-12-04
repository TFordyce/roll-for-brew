import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";
import { withSqlStates } from "@/lib/api/sqlState";

export type DrinkType = "tea" | "coffee";

const SQL_STATE: Record<string, string> = {
  order_drink_type_invalid: "RFB28",
  order_round_not_open: "RFB29",
  order_window_closed: "RFB30",
};

// The Filler slice (#565, retired at #662): placing an Order calls the C# API only. Its transaction bumps
// rooms.version and sends room-changed, so the caller sends nothing. A refusal comes back as RFB28-30.
export async function submitOrder(
  supabase: SupabaseClient,
  roundId: string,
  drinkType: DrinkType,
  api: () => Pick<ApiClient, "submitOrder"> = () => apiClientFor(supabase),
): Promise<void> {
  await withSqlStates(() => api().submitOrder(roundId, drinkType), SQL_STATE);
}
