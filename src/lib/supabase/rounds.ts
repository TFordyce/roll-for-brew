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

export async function roundHasAnyRolls(
  supabase: SupabaseClient,
  roundId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<boolean> {
  return (await api().getRoundHasAnyRolls(roundId)).hasAnyRolls;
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
  api: ApiFactory = defaultApi(supabase),
): Promise<ActiveRound | null> {
  const { round } = await api().getActiveRound(roomId);
  if (!round) return null;

  return {
    id: round.id,
    roomId: round.roomId,
    startedBy: round.startedBy,
    status: round.status as RoundStatus,
    startedAt: round.startedAt,
    closedAt: round.closedAt,
    currentLayer: Number(round.currentLayer),
  };
}

export async function getRoundRoomId(
  supabase: SupabaseClient,
  roundId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<string> {
  return (await api().getRound(roundId)).roomId;
}
