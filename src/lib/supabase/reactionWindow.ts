import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient, type ReactionCastOptions } from "@/lib/api/client";
import { useApiForRound } from "./rounds";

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

// Slice 5b (#556): the spend goes to the API when its port flag is on for the round's room, and
// keeps its SQL `.rpc` otherwise. Flags: docs/port/spell-dice-bridges.md.
export async function spendCourageToken(
  supabase: SupabaseClient,
  roundId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<string> {
  if (await useApiForRound(supabase, "spendCourageToken", roundId)) {
    return (await api().spendCourageToken(roundId)).castId;
  }
  const { data, error } = await supabase.rpc("spend_courage_token", { p_round_id: roundId });
  if (error) throw error;
  return data as string;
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
