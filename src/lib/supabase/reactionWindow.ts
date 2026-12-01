import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient, type ReactionCastOptions } from "@/lib/api/client";

export type ReactionStackEntry = {
  castId: string;
  cardName: string;
  casterId: string;
  casterName: string;
  targetStamp: "SELF" | "OPPONENT" | "PLAYER" | "TABLE" | "CARD" | "WILD";
  negated: boolean;
  parentCastId: string | null;
  seq: number;
};

export type ReactionWindowPendingPlayer = {
  playerId: string;
  displayName: string;
};

export async function castReactionSpellCard(
  supabase: SupabaseClient,
  roundId: string,
  options: ReactionCastOptions = {},
  api: ApiFactory = defaultApi(supabase),
): Promise<string | null> {
  return (await api().castReactionSpellCard(roundId, options)).castId;
}

export type CourageToken = {
  effectId: string;
  giverPlayerId: string;
  giverDisplayName: string;
  dice: string;
};

// Slice 5b: the spend is API-only, since slice 5 retired its SQL at #557.
// Bridges: docs/port/spell-dice-bridges.md.
export async function spendCourageToken(
  supabase: SupabaseClient,
  roundId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<string> {
  return (await api().spendCourageToken(roundId)).castId;
}

// The Reaction cast, pass and Skip vote run
// on the C# API (spec #533, slice 6). Bridges: docs/port/reaction-window-bridges.md and
// reaction-cast-bridges.md.
type ApiFactory = () => ApiClient;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

export async function passReactionWindow(
  supabase: SupabaseClient,
  roundId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<boolean> {
  return (await api().passReactionWindow(roundId)).closed;
}

export async function voteSkipReactionWindow(
  supabase: SupabaseClient,
  roundId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<boolean> {
  return (await api().voteSkipReactionWindow(roundId)).closed;
}
