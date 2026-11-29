import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient, type CastOptions } from "@/lib/api/client";

export type PendingCast = {
  castId: string;
  cardName: string;
  target: "OPPONENT" | "PLAYER" | "WILD";
};

export type ActiveEffectBadge = {
  effectId: string;
  targetPlayerId: string;
  cardName: string;
  tier: "common" | "rare" | "epic";
  polarity: "positive" | "negative" | null;
  roundsRemaining: number;
};

export type DispellableEffect = {
  effectId: string;
  targetPlayerId: string;
  targetDisplayName: string;
  cardName: string;
  tier: "common" | "rare" | "epic";
};

export type PendingSpellDie = {
  castId: string;
  cardName: string;
  dice: string;
};

// The casting commands, the Pending Spell Die resolvers and the Revolt pick are API-only: slice 5
// retired its SQL at #557. Bridges: docs/port/spell-casting-bridges.md and spell-dice-bridges.md.
type ApiFactory = () => ApiClient;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

export async function castSpellCard(
  supabase: SupabaseClient,
  roundId: string,
  options: CastOptions = {},
  api: ApiFactory = defaultApi(supabase),
): Promise<string> {
  return (await api().castSpellCard(roundId, options)).castId as string;
}

export async function setSpellCastTarget(
  supabase: SupabaseClient,
  roundId: string,
  castId: string,
  targetPlayerId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().setSpellCastTarget(roundId, castId, targetPlayerId);
}

export async function setTeaPartyRevoltTarget(
  supabase: SupabaseClient,
  roundId: string,
  targetPlayerId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().setTeaPartyRevoltTarget(roundId, targetPlayerId);
}

export type CompelledCast = {
  castingTime: "A" | "R";
  cardName: string;
  brewmageddonCasterId: string;
};

export async function endActiveEffect(
  supabase: SupabaseClient,
  roundId: string,
  effectId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().endActiveEffect(roundId, effectId);
}

export async function resolvePendingSpellDieInApp(
  supabase: SupabaseClient,
  roundId: string,
  castId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<number> {
  return (await api().resolvePendingSpellDieInApp(roundId, castId)).value;
}

export async function resolvePendingSpellDieManual(
  supabase: SupabaseClient,
  roundId: string,
  castId: string,
  value: number,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().resolvePendingSpellDieManual(roundId, castId, value);
}
