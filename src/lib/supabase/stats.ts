import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";

export type StatsWindow = "all_time" | "last_30_days";

export function windowFromParam(value: string | undefined): StatsWindow {
  return value === "last_30_days" ? "last_30_days" : "all_time";
}

type LeaderboardPlayer = {
  playerId: string;
  displayName: string | null;
  email: string;
};

export type CupsMadeEntry = LeaderboardPlayer & { cupsMade: number };
export type RoundsLostEntry = LeaderboardPlayer & { roundsLost: number };
export type LossPercentageEntry = LeaderboardPlayer & {
  roundsPlayed: number;
  roundsLost: number;
  lossPercentage: number;
};
export type ModifierPeakEntry = LeaderboardPlayer & { peakModifier: number };

export type RoomHistoryEntry = {
  roomId: string;
  date: string;
  resolvedRoundCount: number;
};

export type RoomRoundEntry = {
  roundId: string;
  resolvedAt: string;
  cupsMade: number;
  starterId: string;
  starterDisplayName: string | null;
  starterEmail: string;
  brewerId: string;
  brewerDisplayName: string | null;
  brewerEmail: string;
  hasProxyRoll: boolean;
  backfilled: boolean;
};

export type RoomAdjustmentEntry = {
  adjustmentId: string;
  createdAt: string;
  delta: number;
  reason: string;
  actorId: string;
  actorDisplayName: string | null;
  actorEmail: string;
  targetId: string;
  targetDisplayName: string | null;
  targetEmail: string;
};

type ApiFactory = () => ApiClient;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

// The stats_* views stay in Postgres; the API reads them (#663).
export async function getCupsMadeLeaderboard(
  supabase: SupabaseClient,
  window: StatsWindow,
  api: ApiFactory = defaultApi(supabase),
): Promise<CupsMadeEntry[]> {
  return (await api().getCupsMadeLeaderboard(window)).map((row) => ({
    playerId: row.playerId,
    displayName: row.displayName,
    email: row.email,
    cupsMade: Number(row.cupsMade),
  }));
}

export async function getRoundsLostLeaderboard(
  supabase: SupabaseClient,
  window: StatsWindow,
  api: ApiFactory = defaultApi(supabase),
): Promise<RoundsLostEntry[]> {
  return (await api().getRoundsLostLeaderboard(window)).map((row) => ({
    playerId: row.playerId,
    displayName: row.displayName,
    email: row.email,
    roundsLost: Number(row.roundsLost),
  }));
}

export async function getLossPercentageLeaderboard(
  supabase: SupabaseClient,
  window: StatsWindow,
  api: ApiFactory = defaultApi(supabase),
): Promise<LossPercentageEntry[]> {
  return (await api().getLossPercentageLeaderboard(window)).map((row) => ({
    playerId: row.playerId,
    displayName: row.displayName,
    email: row.email,
    roundsPlayed: Number(row.roundsPlayed),
    roundsLost: Number(row.roundsLost),
    lossPercentage: Number(row.lossPercentage),
  }));
}

export async function getModifierPeakLeaderboard(
  supabase: SupabaseClient,
  window: StatsWindow,
  api: ApiFactory = defaultApi(supabase),
): Promise<ModifierPeakEntry[]> {
  return (await api().getModifierPeakLeaderboard(window)).map((row) => ({
    playerId: row.playerId,
    displayName: row.displayName,
    email: row.email,
    peakModifier: Number(row.peakModifier),
  }));
}

export type PlayerStatsSnapshot = {
  cupsMade: number;
  roundsLost: number;
  roundsPlayed: number;
  lossPercentage: number;
  peakModifier: number;
};

export async function getPlayerStatsSnapshot(
  supabase: SupabaseClient,
  playerId: string,
  window: StatsWindow,
): Promise<PlayerStatsSnapshot> {
  const [cupsMade, roundsLost, lossPercentage, modifierPeak] = await Promise.all([
    getCupsMadeLeaderboard(supabase, window),
    getRoundsLostLeaderboard(supabase, window),
    getLossPercentageLeaderboard(supabase, window),
    getModifierPeakLeaderboard(supabase, window),
  ]);

  const lossEntry = lossPercentage.find((e) => e.playerId === playerId);

  return {
    cupsMade: cupsMade.find((e) => e.playerId === playerId)?.cupsMade ?? 0,
    roundsLost: roundsLost.find((e) => e.playerId === playerId)?.roundsLost ?? 0,
    roundsPlayed: lossEntry?.roundsPlayed ?? 0,
    lossPercentage: lossEntry?.lossPercentage ?? 0,
    peakModifier: modifierPeak.find((e) => e.playerId === playerId)?.peakModifier ?? 0,
  };
}

export async function getRoomHistory(
  supabase: SupabaseClient,
  api: ApiFactory = defaultApi(supabase),
): Promise<RoomHistoryEntry[]> {
  return (await api().getRoomHistory()).map((row) => ({
    roomId: row.roomId,
    date: row.date ?? "",
    resolvedRoundCount: Number(row.resolvedRoundCount),
  }));
}

export async function getRoomRounds(
  supabase: SupabaseClient,
  roomId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<RoomRoundEntry[]> {
  return (await api().getRoomRounds(roomId)).map((row) => ({
    roundId: row.roundId,
    resolvedAt: row.resolvedAt ?? "",
    cupsMade: Number(row.cupsMade),
    starterId: row.starterId,
    starterDisplayName: row.starterDisplayName,
    starterEmail: row.starterEmail,
    brewerId: row.brewerId,
    brewerDisplayName: row.brewerDisplayName,
    brewerEmail: row.brewerEmail,
    hasProxyRoll: row.hasProxyRoll,
    backfilled: row.backfilled,
  }));
}

export async function getRoomAdjustments(
  supabase: SupabaseClient,
  roomId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<RoomAdjustmentEntry[]> {
  return (await api().getRoomAdjustments(roomId)).map((row) => ({
    adjustmentId: row.adjustmentId,
    createdAt: row.createdAt ?? "",
    delta: Number(row.delta),
    reason: row.reason,
    actorId: row.actorId,
    actorDisplayName: row.actorDisplayName,
    actorEmail: row.actorEmail,
    targetId: row.targetId,
    targetDisplayName: row.targetDisplayName,
    targetEmail: row.targetEmail,
  }));
}

export async function getBrewRatingAverage(
  supabase: SupabaseClient,
  playerId: string,
  window: StatsWindow,
  api: ApiFactory = defaultApi(supabase),
): Promise<number | null> {
  const { averageScore } = await api().getBrewRatingAverage(playerId, window);
  return averageScore === null ? null : Number(averageScore);
}

export async function getPlayerAvatars(
  supabase: SupabaseClient,
  playerIds: string[],
  api: ApiFactory = defaultApi(supabase),
): Promise<Map<string, string | null>> {
  const uniqueIds = [...new Set(playerIds)];
  if (uniqueIds.length === 0) return new Map();

  const rows = await api().listPlayers({ ids: uniqueIds });
  return new Map(rows.map((row) => [row.id, row.avatarUrl]));
}
