import type { SupabaseClient, User } from "@supabase/supabase-js";
import { ApiError, apiClientFor, type ApiClient } from "@/lib/api/client";

type ApiFactory = () => Pick<ApiClient, "getPlayer" | "listPlayers">;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

export function googlePlayerId(user: User): string {
  return (user.user_metadata.sub as string | undefined) ?? user.id;
}

export async function getCurrentPlayer(
  supabase: SupabaseClient,
): Promise<{ playerId: string; user: User } | null> {
  const {
    data: { user },
  } = await supabase.auth.getUser();

  if (!user) return null;
  return { playerId: googlePlayerId(user), user };
}

export type PlayerProfile = {
  id: string;
  displayName: string | null;
  email: string;
  avatarUrl: string | null;
  isAdmin: boolean;
  isTest: boolean;
};

/** One player, or null when there is no such player. */
export async function getPlayer(
  supabase: SupabaseClient,
  playerId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<PlayerProfile | null> {
  try {
    return await api().getPlayer(playerId);
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) return null;
    throw error;
  }
}

export async function getIsAdmin(
  supabase: SupabaseClient,
  playerId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<boolean> {
  return (await getPlayer(supabase, playerId, api))?.isAdmin === true;
}

export type RealPlayer = { id: string; displayName: string | null; email: string };

export async function getRealPlayers(supabase: SupabaseClient, api: ApiFactory = defaultApi(supabase)): Promise<RealPlayer[]> {
  return playersWhere(api, false);
}

/** The Test Players (the Test Room's fixed roster), for the admin card page's test copies (#644). */
export async function getTestPlayers(supabase: SupabaseClient, api: ApiFactory = defaultApi(supabase)): Promise<RealPlayer[]> {
  return playersWhere(api, true);
}

async function playersWhere(api: ApiFactory, isTest: boolean): Promise<RealPlayer[]> {
  return (await api().listPlayers({ isTest })).map((row) => ({
    id: row.id,
    displayName: row.displayName,
    email: row.email,
  }));
}
