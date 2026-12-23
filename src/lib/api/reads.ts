import { ApiError, type ApiClient } from "./client";
import {
  DEFAULT_ROLL_INPUT_MODE,
  type ActiveRound,
  type AdminModifierAdjustmentListing,
  type AdminRoundListing,
  type CardAssignment,
  type CupsMadeEntry,
  type DrinkType,
  type InDeckSpellCard,
  type LossPercentageEntry,
  type Milk,
  type ModifierAdjustment,
  type ModifierBreakdown,
  type ModifierPeakEntry,
  type PlayerProfile,
  type PlayerStatsSnapshot,
  type RealPlayer,
  type RollInputMode,
  type RoomAdjustmentEntry,
  type RoomHistoryEntry,
  type RoomRoundEntry,
  type RosterEntry,
  type RoundStatus,
  type RoundsLostEntry,
  type SpellCollectionCard,
  type StatsWindow,
  type Sugar,
  type UsualDrink,
} from "./types";

/** One player, or null when there is no such player. */
export async function getPlayer(
  api: Pick<ApiClient, "getPlayer">,
  playerId: string,
): Promise<PlayerProfile | null> {
  try {
    return await api.getPlayer(playerId);
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) return null;
    throw error;
  }
}

export async function getIsAdmin(
  api: Pick<ApiClient, "getPlayer">,
  playerId: string,
): Promise<boolean> {
  return (await getPlayer(api, playerId))?.isAdmin === true;
}

export async function getRealPlayers(api: Pick<ApiClient, "listPlayers">): Promise<RealPlayer[]> {
  return api.listPlayers({ isTest: false });
}

export async function getTestPlayers(api: Pick<ApiClient, "listPlayers">): Promise<RealPlayer[]> {
  return api.listPlayers({ isTest: true });
}

export async function getRoomRoster(
  api: Pick<ApiClient, "getRoomRoster">,
  roomId: string,
): Promise<RosterEntry[]> {
  return api.getRoomRoster(roomId);
}

export async function getAbsentRealPlayers(
  api: Pick<ApiClient, "listPlayers" | "getRoomRoster">,
  roomId: string,
): Promise<RealPlayer[]> {
  const [players, roster] = await Promise.all([getRealPlayers(api), getRoomRoster(api, roomId)]);
  const presentIds = new Set(roster.map((r) => r.playerId));
  return players.filter((p) => !presentIds.has(p.id));
}

export async function getActiveRound(
  api: Pick<ApiClient, "getActiveRound">,
  roomId: string,
): Promise<ActiveRound | null> {
  const { round } = await api.getActiveRound(roomId);
  return round ? { ...round, status: round.status as RoundStatus } : null;
}

export async function getRollInputMode(api: Pick<ApiClient, "getMySettings">): Promise<RollInputMode> {
  return ((await api.getMySettings()).rollInputMode as RollInputMode | null) ?? DEFAULT_ROLL_INPUT_MODE;
}

export async function getUsualDrinks(
  api: Pick<ApiClient, "getUsualDrinks">,
  playerId: string,
): Promise<Record<DrinkType, UsualDrink | null>> {
  const result: Record<DrinkType, UsualDrink | null> = { tea: null, coffee: null };
  for (const row of await api.getUsualDrinks(playerId)) {
    result[row.drinkType as DrinkType] = {
      milk: row.milk as Milk,
      sugar: row.sugar as Sugar,
      decaf: row.decaf,
    };
  }
  return result;
}

export async function getTodaysModifiers(
  api: Pick<ApiClient, "getTodaysModifiers">,
  playerIds: string[],
): Promise<Record<string, number>> {
  if (playerIds.length === 0) return {};
  const rows = await api.getTodaysModifiers(playerIds);
  return Object.fromEntries(rows.map((row) => [row.playerId, row.modifier]));
}

export async function getTodaysModifierAdjustments(
  api: Pick<ApiClient, "getRoomModifierAdjustments">,
  roomId: string,
): Promise<ModifierAdjustment[]> {
  return api.getRoomModifierAdjustments(roomId);
}

export async function listRecentModifierAdjustments(
  api: Pick<ApiClient, "listRecentModifierAdjustments">,
  limit = 50,
): Promise<AdminModifierAdjustmentListing[]> {
  return api.listRecentModifierAdjustments(limit);
}

export async function getModifierBreakdown(
  api: Pick<ApiClient, "getModifierBreakdown">,
  playerId: string,
  roomId: string,
): Promise<ModifierBreakdown> {
  return api.getModifierBreakdown(roomId, playerId);
}

export async function getCardAssignments(
  api: Pick<ApiClient, "adminGetCardAssignments">,
): Promise<CardAssignment[]> {
  return (await api.adminGetCardAssignments()).map((row) => ({
    cardId: row.cardId,
    name: row.name,
    tier: row.tier as CardAssignment["tier"],
    instanceId: row.instanceId,
    location: row.location as CardAssignment["location"],
    heldByPlayerId: row.heldByPlayer,
    heldByDisplayName: row.heldByDisplayName,
    heldByEmail: row.heldByEmail,
    isTestCopy: row.isTestCopy,
  }));
}

export async function listRecentRounds(
  api: Pick<ApiClient, "listRecentRounds">,
  limit = 50,
): Promise<AdminRoundListing[]> {
  return (await api.listRecentRounds(limit)).map((row) => ({
    id: row.id,
    roomId: row.roomId,
    roomDate: row.roomDate ?? "",
    status: row.status as AdminRoundListing["status"],
    startedAt: row.startedAt,
    startedByDisplayName: row.startedByDisplayName,
    startedByEmail: row.startedByEmail,
    brewerDisplayName: row.brewerDisplayName,
    brewerEmail: row.brewerEmail,
    cupsMade: row.cupsMade,
  }));
}

export async function getInDeckSpellCards(
  api: Pick<ApiClient, "getInDeckSpellCards">,
  roomId: string,
): Promise<InDeckSpellCard[]> {
  return (await api.getInDeckSpellCards(roomId)) as InDeckSpellCard[];
}

export async function getPlayerSpellCollection(
  api: Pick<ApiClient, "getPlayerSpellCollection">,
  playerId: string,
): Promise<SpellCollectionCard[]> {
  return (await api.getPlayerSpellCollection(playerId)) as SpellCollectionCard[];
}

export async function getCupsMadeLeaderboard(
  api: Pick<ApiClient, "getCupsMadeLeaderboard">,
  window: StatsWindow,
): Promise<CupsMadeEntry[]> {
  return api.getCupsMadeLeaderboard(window);
}

export async function getRoundsLostLeaderboard(
  api: Pick<ApiClient, "getRoundsLostLeaderboard">,
  window: StatsWindow,
): Promise<RoundsLostEntry[]> {
  return api.getRoundsLostLeaderboard(window);
}

export async function getLossPercentageLeaderboard(
  api: Pick<ApiClient, "getLossPercentageLeaderboard">,
  window: StatsWindow,
): Promise<LossPercentageEntry[]> {
  return api.getLossPercentageLeaderboard(window);
}

export async function getModifierPeakLeaderboard(
  api: Pick<ApiClient, "getModifierPeakLeaderboard">,
  window: StatsWindow,
): Promise<ModifierPeakEntry[]> {
  return api.getModifierPeakLeaderboard(window);
}

export async function getPlayerStatsSnapshot(
  api: Pick<
    ApiClient,
    | "getCupsMadeLeaderboard"
    | "getRoundsLostLeaderboard"
    | "getLossPercentageLeaderboard"
    | "getModifierPeakLeaderboard"
  >,
  playerId: string,
  window: StatsWindow,
): Promise<PlayerStatsSnapshot> {
  const [cupsMade, roundsLost, lossPercentage, modifierPeak] = await Promise.all([
    getCupsMadeLeaderboard(api, window),
    getRoundsLostLeaderboard(api, window),
    getLossPercentageLeaderboard(api, window),
    getModifierPeakLeaderboard(api, window),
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
  api: Pick<ApiClient, "getRoomHistory">,
): Promise<RoomHistoryEntry[]> {
  return (await api.getRoomHistory()).map((row) => ({ ...row, date: row.date ?? "" }));
}

export async function getRoomRounds(
  api: Pick<ApiClient, "getRoomRounds">,
  roomId: string,
): Promise<RoomRoundEntry[]> {
  return (await api.getRoomRounds(roomId)).map((row) => ({ ...row, resolvedAt: row.resolvedAt ?? "" }));
}

export async function getRoomAdjustments(
  api: Pick<ApiClient, "getRoomAdjustments">,
  roomId: string,
): Promise<RoomAdjustmentEntry[]> {
  return (await api.getRoomAdjustments(roomId)).map((row) => ({ ...row, createdAt: row.createdAt ?? "" }));
}

export async function getBrewRatingAverage(
  api: Pick<ApiClient, "getBrewRatingAverage">,
  playerId: string,
  window: StatsWindow,
): Promise<number | null> {
  return (await api.getBrewRatingAverage(playerId, window)).averageScore;
}

export async function getPlayerAvatars(
  api: Pick<ApiClient, "listPlayers">,
  playerIds: string[],
): Promise<Map<string, string | null>> {
  const uniqueIds = [...new Set(playerIds)];
  if (uniqueIds.length === 0) return new Map();
  const rows = await api.listPlayers({ ids: uniqueIds });
  return new Map(rows.map((row) => [row.id, row.avatarUrl]));
}
