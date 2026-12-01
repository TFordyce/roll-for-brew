import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";

export type RoundStatus = "open" | "closed" | "resolved" | "cancelled";

export type ActiveRound = {
  id: string;
  roomId: string;
  startedBy: string;
  status: RoundStatus;
  startedAt: string;
  closedAt: string | null;
  currentLayer: number;
};

export type RoundParticipant = {
  playerId: string;
  displayName: string | null;
  email: string;
  avatarUrl: string | null;
  declaredAt: string;
  excludedAt: string | null;
};

type ApiFactory = () => ApiClient;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

export async function startRound(
  supabase: SupabaseClient,
  roomId?: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<string> {
  return (await api().startRound(roomId)).roundId as string;
}

export async function declareIn(supabase: SupabaseClient, roundId: string, api: ApiFactory = defaultApi(supabase)): Promise<void> {
  await api().declareIn(roundId);
}

export async function declareInLate(supabase: SupabaseClient, roundId: string, api: ApiFactory = defaultApi(supabase)): Promise<void> {
  await api().declareInLate(roundId);
}

export async function roundHasAnyRolls(supabase: SupabaseClient, roundId: string): Promise<boolean> {
  const { data, error } = await supabase.rpc("round_has_any_rolls", { p_round_id: roundId });
  if (error) throw error;
  return data as boolean;
}

export async function withdrawDeclaration(supabase: SupabaseClient, roundId: string, api: ApiFactory = defaultApi(supabase)): Promise<void> {
  await api().withdrawDeclaration(roundId);
}

export async function closeRound(supabase: SupabaseClient, roundId: string, api: ApiFactory = defaultApi(supabase)): Promise<void> {
  await api().closeRound(roundId);
}

export async function getActiveRound(
  supabase: SupabaseClient,
  roomId: string,
): Promise<ActiveRound | null> {
  const { data, error } = await supabase
    .from("rounds")
    .select("id, room_id, started_by, status, started_at, closed_at, current_layer")
    .eq("room_id", roomId)
    .in("status", ["open", "closed"])
    .maybeSingle();

  if (error) throw error;
  if (!data) return null;

  return {
    id: data.id as string,
    roomId: data.room_id as string,
    startedBy: data.started_by as string,
    status: data.status as RoundStatus,
    startedAt: data.started_at as string,
    closedAt: data.closed_at as string | null,
    currentLayer: data.current_layer as number,
  };
}

export async function getRoundRoomId(supabase: SupabaseClient, roundId: string): Promise<string> {
  const { data, error } = await supabase
    .from("rounds")
    .select("room_id")
    .eq("id", roundId)
    .single();

  if (error) throw error;
  return data.room_id as string;
}

