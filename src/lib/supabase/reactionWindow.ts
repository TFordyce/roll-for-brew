import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient, type ReactionCastOptions } from "@/lib/api/client";
import { SKIP_VOTE_GRACE_MS, type SkipVoteState } from "@/lib/game/skipVote";
import { useApiForRound } from "./rounds";

export type OpenReactionWindow = {
  windowId: string;
  layer: number;
  pollRound: number;
  eligible: boolean;
  alreadyPassed: boolean;
};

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

export async function getOpenReactionWindow(
  supabase: SupabaseClient,
  roundId: string,
): Promise<OpenReactionWindow | null> {
  const { data, error } = await supabase.rpc("get_open_reaction_window", { p_round_id: roundId });
  if (error) throw error;

  const rows = (data ?? []) as {
    window_id: string;
    layer: number;
    poll_round: number;
    eligible: boolean;
    already_passed: boolean;
  }[];
  const [row] = rows;
  if (!row) return null;

  return {
    windowId: row.window_id,
    layer: row.layer,
    pollRound: row.poll_round,
    eligible: row.eligible,
    alreadyPassed: row.already_passed,
  };
}

export type ReactionWindowPendingPlayer = {
  playerId: string;
  displayName: string;
};

// Slice 6b (#559): the Reaction cast goes to the API when its port flag is on for the round's room,
// and keeps its SQL `.rpc` otherwise. Flags: docs/port/reaction-cast-bridges.md.
export async function castReactionSpellCard(
  supabase: SupabaseClient,
  roundId: string,
  options: ReactionCastOptions = {},
  api: ApiFactory = defaultApi(supabase),
): Promise<string | null> {
  if (await useApiForRound(supabase, "castReactionSpellCard", roundId)) {
    return (await api().castReactionSpellCard(roundId, options)).castId;
  }
  const { data, error } = await supabase.rpc("cast_reaction_spell_card", {
    p_round_id: roundId,
    p_target_player_id: options.targetPlayerId ?? null,
    p_target_cast_id: options.targetCastId ?? null,
    p_spend_amount: options.spendAmount ?? null,
  });
  if (error) throw error;
  return data as string;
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

// Slice 6a (#558): pass, Skip vote, the stall backstop and the stall-recovery close go to the API
// when their port flag is on for the round's room, and keep their SQL `.rpc` otherwise.
// Flags: docs/port/reaction-window-bridges.md.
type ApiFactory = () => ApiClient;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

export async function passReactionWindow(
  supabase: SupabaseClient,
  roundId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<boolean> {
  if (await useApiForRound(supabase, "passReactionWindow", roundId)) {
    return (await api().passReactionWindow(roundId)).closed;
  }
  const { data, error } = await supabase.rpc("pass_reaction_window", { p_round_id: roundId });
  if (error) throw error;
  return data as boolean;
}

export type ReactionSkipVote = SkipVoteState & { pollRoundStartedAt: string };

export async function getReactionSkipVote(
  supabase: SupabaseClient,
  roundId: string,
): Promise<ReactionSkipVote | null> {
  const { data, error } = await supabase.rpc("get_reaction_window_skip_vote", { p_round_id: roundId });
  if (error) throw error;

  const [row] = (data ?? []) as {
    poll_round_started_at: string;
    votes: number;
    threshold: number;
    has_voted: boolean;
    can_vote: boolean;
    waited_on: boolean;
  }[];
  if (!row) return null;

  return {
    pollRoundStartedAt: row.poll_round_started_at,
    votes: row.votes,
    threshold: row.threshold,
    hasVoted: row.has_voted,
    canVote: row.can_vote,
    waitedOn: row.waited_on,
    graceEndsAt: new Date(new Date(row.poll_round_started_at).getTime() + SKIP_VOTE_GRACE_MS),
  };
}

export async function voteSkipReactionWindow(
  supabase: SupabaseClient,
  roundId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<boolean> {
  if (await useApiForRound(supabase, "voteSkipReactionWindow", roundId)) {
    return (await api().voteSkipReactionWindow(roundId)).closed;
  }
  const { data, error } = await supabase.rpc("vote_skip_reaction_window", { p_round_id: roundId });
  if (error) throw error;
  return data as boolean;
}

export async function timeOutReactionWindow(
  supabase: SupabaseClient,
  roundId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<string[]> {
  if (await useApiForRound(supabase, "timeOutReactionWindow", roundId)) {
    return (await api().timeOutReactionWindow(roundId)).playerIds;
  }
  const { data, error } = await supabase.rpc("time_out_reaction_window", { p_round_id: roundId });
  if (error) throw error;
  return (data as string[] | null) ?? [];
}

export async function countEligibleReactionHolders(supabase: SupabaseClient, roundId: string): Promise<number> {
  const { data, error } = await supabase.rpc("count_eligible_reaction_holders", { p_round_id: roundId });
  if (error) throw error;
  return (data as number) ?? 0;
}

// Stall recovery's close. On the API path the endpoint closes the window only while nobody has a
// Reaction Source; the caller already checked that, so the answer is the same.
export async function closeReactionWindow(
  supabase: SupabaseClient,
  roundId: string,
  windowId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  if (await useApiForRound(supabase, "closeReactionWindow", roundId)) {
    await api().closeReactionWindow(roundId, windowId);
    return;
  }
  const { error } = await supabase.rpc("close_reaction_window", { p_window_id: windowId });
  if (error) throw error;
}

