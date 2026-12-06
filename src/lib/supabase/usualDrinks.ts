import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";

export type DrinkType = "tea" | "coffee";

export const DRINK_TYPES: DrinkType[] = ["tea", "coffee"];

export type Milk = "Dairy" | "Oat" | "Soy" | "None";

export const MILK_OPTIONS: Milk[] = ["Dairy", "Oat", "Soy", "None"];

export type Sugar = "None" | "Sprinkle" | "Half Tsp" | "1 Tsp" | "1.5 Tsp" | "2 Tsp" | "3 Tsp";

export const SUGAR_OPTIONS: Sugar[] = ["None", "Sprinkle", "Half Tsp", "1 Tsp", "1.5 Tsp", "2 Tsp", "3 Tsp"];

export type UsualDrink = { milk: Milk; sugar: Sugar; decaf: boolean };

type ApiFactory = () => Pick<ApiClient, "getUsualDrinks" | "setMyUsualDrink">;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

/** Any player's Usuals: they are readable by everyone, like the round menu that shows them. */
export async function getUsualDrinks(
  supabase: SupabaseClient,
  playerId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<Record<DrinkType, UsualDrink | null>> {
  const result: Record<DrinkType, UsualDrink | null> = { tea: null, coffee: null };
  for (const row of await api().getUsualDrinks(playerId)) {
    result[row.drinkType as DrinkType] = { milk: row.milk as Milk, sugar: row.sugar as Sugar, decaf: row.decaf };
  }
  return result;
}

/** Sets the signed-in player's own Usual for one drink type. */
export async function setUsualDrink(
  supabase: SupabaseClient,
  drinkType: DrinkType,
  milk: Milk,
  sugar: Sugar,
  decaf: boolean,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().setMyUsualDrink(drinkType, { milk, sugar, decaf });
}
