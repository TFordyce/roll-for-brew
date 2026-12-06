import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";
import { getRealPlayers, type RealPlayer } from "./players";

export type RosterEntry = {
  playerId: string;
  displayName: string | null;
  email: string;
  avatarUrl: string | null;
  modifier: number;
  isTest: boolean;
};

export async function enterTodaysRoom(
  supabase: SupabaseClient,
  api: () => Pick<ApiClient, "enterTodaysRoom"> = () => apiClientFor(supabase),
): Promise<string> {
  return (await api().enterTodaysRoom()).roomId;
}

export async function getRoomRoster(
  supabase: SupabaseClient,
  roomId: string,
  api: () => Pick<ApiClient, "getRoomRoster"> = () => apiClientFor(supabase),
): Promise<RosterEntry[]> {
  return (await api().getRoomRoster(roomId)).map((row) => ({
    playerId: row.playerId,
    displayName: row.displayName,
    email: row.email,
    avatarUrl: row.avatarUrl,
    modifier: Number(row.modifier),
    isTest: row.isTest,
  }));
}

export async function getAbsentRealPlayers(
  supabase: SupabaseClient,
  roomId: string,
): Promise<RealPlayer[]> {
  const [players, roster] = await Promise.all([getRealPlayers(supabase), getRoomRoster(supabase, roomId)]);
  const presentIds = new Set(roster.map((r) => r.playerId));
  return players.filter((p) => !presentIds.has(p.id));
}

export async function getTestRoomId(
  supabase: SupabaseClient,
  api: () => Pick<ApiClient, "getTestRoom"> = () => apiClientFor(supabase),
): Promise<string | null> {
  return (await api().getTestRoom()).roomId;
}
