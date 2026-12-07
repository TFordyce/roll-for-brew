import type { SupabaseClient } from "@supabase/supabase-js";
import type { paths } from "./schema";

type EnterRoomResponse =
  paths["/rooms/today/entry"]["post"]["responses"][200]["content"]["application/json"];

type RatingIdResponse =
  paths["/brew-ratings/{roundId}"]["put"]["responses"][200]["content"]["application/json"];

type AdjustmentIdResponse =
  paths["/modifier-adjustments"]["post"]["responses"][200]["content"]["application/json"];

export type RoomModifierAdjustmentRow =
  paths["/rooms/{roomId}/modifier-adjustments"]["get"]["responses"][200]["content"]["application/json"][number];

export type RecentModifierAdjustmentRow =
  paths["/modifier-adjustments/recent"]["get"]["responses"][200]["content"]["application/json"][number];

export type ModifierBreakdownResponse =
  paths["/rooms/{roomId}/players/{playerId}/modifier-breakdown"]["get"]["responses"][200]["content"]["application/json"];

// The advance/finalize endpoints return SQL's own outcome jsonb unchanged (the
// shadow passes SQL's payload through); callers map it with toLayerOutcome.
export type AdvanceOutcomeResponse =
  paths["/rounds/{roundId}/advance"]["post"]["responses"][200]["content"]["application/json"];

export type RoomViewResponse =
  paths["/rooms/{roomId}/view"]["get"]["responses"][200]["content"]["application/json"];

export type RoundRecapResponse =
  paths["/rounds/{roundId}/recap"]["get"]["responses"][200]["content"]["application/json"];

type StartRoundResponse =
  paths["/rounds"]["post"]["responses"][200]["content"]["application/json"];

/** `version` is the bumped rooms.version, or null when the command changed nothing. */
export type CommandResponse =
  paths["/rounds/{roundId}/close"]["post"]["responses"][200]["content"]["application/json"];

/** A roll submission's answer: the value that was recorded, and the bumped rooms.version. */
export type RollResponse = { value: number; version: number | null };

/** A spell draw's answer: the drawn instance (null when nothing was drawn) and the bumped rooms.version. */
export type DrawResponse = { instanceId: string | null; needsSwapDecision: boolean; version: number };

/** A cast's answer: its first cast row (null for a card that wrote none) and the bumped rooms.version. */
export type CastResponse = { castId: string | null; version: number | null };

/** A server-rolled Pending Spell Die: its raw total and the bumped rooms.version. */
export type DieRollResponse = { value: number; version: number | null };

/** A Courage Token spend: the spend's cast row (a Pending Spell Die) and the bumped rooms.version. */
export type SpendResponse = { castId: string; version: number | null };

/** A Reaction Window pass, Skip vote or stall-recovery close: whether the window closed, and the bumped rooms.version. */
export type WindowResponse = { closed: boolean; version: number | null };

/** The stall backstop: who was auto-passed (empty when no window was open), and the bumped rooms.version. */
export type TimeOutResponse = { playerIds: string[]; version: number | null };

/** `castId` is the cast's first row, or null for a card that wrote none. */
export type ReactionCastResponse = { castId: string | null; version: number | null };

/** `closedRoundId` is the round whose Reaction Window this swap closed, or null. */
export type CardSwapResponse = { closedRoundId: string | null; version: number };

export type ReactionCastOptions = { targetPlayerId?: string; targetCastId?: string; spendAmount?: number };

export type CastOptions = {
  targetPlayerId?: string;
  chosenPlayerIds?: string[];
  declaredNumber?: number;
  invokedCardName?: string;
};

export type AdminCardAssignmentRow =
  paths["/admin/card-assignments"]["get"]["responses"][200]["content"]["application/json"][number];

export type AdminAllocationResponse =
  paths["/admin/cards/{cardId}/allocation"]["post"]["responses"][200]["content"]["application/json"];

export type WhitelistEntryResponse = Json<"/admin/whitelist">[number];

export type AddToWhitelistResponse =
  paths["/admin/whitelist"]["post"]["responses"][200]["content"]["application/json"];

type BackfillResponse =
  paths["/rounds/backfill"]["post"]["responses"][200]["content"]["application/json"];

type Json<P extends keyof paths> = paths[P] extends { get: { responses: { 200: { content: { "application/json": infer T } } } } }
  ? T
  : never;

export type PlayerResponse = Json<"/players/{playerId}">;
export type UsualDrinkResponse = Json<"/players/{playerId}/usual-drinks">[number];
export type SettingsResponse = Json<"/me/settings">;
export type RosterEntryResponse = Json<"/rooms/{roomId}/roster">[number];
export type RoundSummaryResponse = Json<"/rounds/{roundId}">;
export type LayerRollersResponse = Json<"/rounds/{roundId}/layers/{layer}/rollers">;
export type RecentRoundResponse = Json<"/rounds/recent">[number];
export type PlayerModifierResponse = Json<"/rooms/today/modifiers">[number];
export type CatalogCardResponse = Json<"/spell-cards">[number];
export type InDeckCardResponse = Json<"/rooms/{roomId}/in-deck-spell-cards">[number];
export type CollectionCardResponse = Json<"/players/{playerId}/spell-collection">[number];
export type CupsMadeEntryResponse = Json<"/stats/cups-made">[number];
export type RoundsLostEntryResponse = Json<"/stats/rounds-lost">[number];
export type LossPercentageEntryResponse = Json<"/stats/loss-percentage">[number];
export type ModifierPeakEntryResponse = Json<"/stats/modifier-peak">[number];
export type RoomHistoryEntryResponse = Json<"/stats/rooms">[number];
export type RoomRoundEntryResponse = Json<"/stats/rooms/{roomId}/rounds">[number];
export type RoomAdjustmentEntryResponse = Json<"/stats/rooms/{roomId}/adjustments">[number];
export type StatsWindowParam = "all_time" | "last_30_days";

/** A refusal from the API: its problem+json `code` and `detail`, for wrappers that switch on them. */
export class ApiError extends Error {
  constructor(
    path: string,
    readonly status: number,
    readonly code?: string,
    readonly detail?: string,
    title?: string,
  ) {
    super(`API ${path} failed: ${status} ${code ?? title ?? ""}`.trim());
    this.name = "ApiError";
  }
}

export interface ApiClient {
  submitBrewRating(roundId: string, score: number): Promise<RatingIdResponse>;
  withdrawBrewRating(roundId: string): Promise<void>;
  rateSpellCard(cardId: string, score: number): Promise<RatingIdResponse>;
  withdrawSpellCardRating(cardId: string): Promise<void>;
  submitOrder(roundId: string, drinkType: string): Promise<void>;
  logModifierAdjustment(targetPlayerId: string, delta: number, reason: string): Promise<AdjustmentIdResponse>;
  deleteModifierAdjustment(adjustmentId: string): Promise<void>;
  adminDeleteModifierAdjustment(adjustmentId: string, reason: string): Promise<void>;
  getRoomModifierAdjustments(roomId: string): Promise<RoomModifierAdjustmentRow[]>;
  listRecentModifierAdjustments(limit: number): Promise<RecentModifierAdjustmentRow[]>;
  getModifierBreakdown(roomId: string, playerId: string): Promise<ModifierBreakdownResponse>;
  advanceLayer(roundId: string): Promise<AdvanceOutcomeResponse>;
  finalizeLayer(roundId: string): Promise<AdvanceOutcomeResponse>;
  getRoomView(roomId: string): Promise<RoomViewResponse>;
  enterTodaysRoom(): Promise<EnterRoomResponse>;
  setActingAs(targetPlayerId: string): Promise<void>;
  getRoundRecap(roundId: string): Promise<RoundRecapResponse>;
  startRound(roomId?: string): Promise<StartRoundResponse>;
  declareIn(roundId: string): Promise<CommandResponse>;
  declareInLate(roundId: string): Promise<CommandResponse>;
  withdrawDeclaration(roundId: string): Promise<CommandResponse>;
  closeRound(roundId: string): Promise<CommandResponse>;
  cancelRound(roundId: string): Promise<CommandResponse>;
  excludeRoundParticipant(roundId: string, playerId: string, layer: number): Promise<CommandResponse>;
  confirmRoundReplay(roundId: string): Promise<CommandResponse>;
  declineRoundReplay(roundId: string): Promise<CommandResponse>;
  submitRoll(roundId: string): Promise<RollResponse>;
  submitManualRoll(roundId: string, value: number): Promise<RollResponse>;
  submitRollAs(roundId: string, playerId: string): Promise<RollResponse>;
  submitManualRollAs(roundId: string, playerId: string, value: number): Promise<RollResponse>;
  adminProxyRoll(roundId: string, playerId: string, value: number): Promise<RollResponse>;
  recordPendingSpellDraw(roundId: string, trigger: "nat1" | "nat20"): Promise<CommandResponse>;
  drawPendingSpellCard(roundId: string): Promise<DrawResponse>;
  drawPendingSpellCardManual(roundId: string, cardId: string): Promise<DrawResponse>;
  drawSpellCardAs(roundId: string, trigger: "nat1" | "nat20", playerId: string, cardId?: string): Promise<DrawResponse>;
  castSpellCard(roundId: string, options: CastOptions): Promise<CastResponse>;
  setSpellCastTarget(roundId: string, castId: string, targetPlayerId: string): Promise<CommandResponse>;
  endActiveEffect(roundId: string, effectId: string): Promise<CommandResponse>;
  resolvePendingSpellDieInApp(roundId: string, castId: string): Promise<DieRollResponse>;
  resolvePendingSpellDieManual(roundId: string, castId: string, value: number): Promise<CommandResponse>;
  setTeaPartyRevoltTarget(roundId: string, targetPlayerId: string): Promise<CommandResponse>;
  spendCourageToken(roundId: string): Promise<SpendResponse>;
  passReactionWindow(roundId: string): Promise<WindowResponse>;
  voteSkipReactionWindow(roundId: string): Promise<WindowResponse>;
  timeOutReactionWindow(roundId: string): Promise<TimeOutResponse>;
  closeReactionWindow(roundId: string, windowId: string): Promise<WindowResponse>;
  castReactionSpellCard(roundId: string, options: ReactionCastOptions): Promise<ReactionCastResponse>;
  resolveCardSwap(roomId: string, keepNew: boolean): Promise<CardSwapResponse>;
  adminGetCardAssignments(): Promise<AdminCardAssignmentRow[]>;
  adminAllocateSpellCard(cardId: string, playerId: string, markChoice: string | null): Promise<AdminAllocationResponse>;
  adminUnassignSpellCard(cardId: string, instanceId?: string): Promise<void>;
  adminDeleteRound(roundId: string, reason: string): Promise<CommandResponse>;
  endTestSession(): Promise<CommandResponse>;
  // #679: the whitelist, replacing the whitelist:add script.
  adminListWhitelist(): Promise<WhitelistEntryResponse[]>;
  adminAddToWhitelist(emails: string[]): Promise<AddToWhitelistResponse>;
  adminRemoveFromWhitelist(email: string): Promise<void>;
  adminBackfillRound(
    participantIds: string[],
    layers: { playerId: string; value: number }[][],
  ): Promise<BackfillResponse>;
  // #663: the reads (and two own-row writes) that were PostgREST calls.
  getPlayer(playerId: string): Promise<PlayerResponse>;
  listPlayers(filter: { isTest?: boolean; ids?: string[] }): Promise<PlayerResponse[]>;
  getUsualDrinks(playerId: string): Promise<UsualDrinkResponse[]>;
  setMyUsualDrink(drinkType: string, drink: { milk: string; sugar: string; decaf: boolean }): Promise<void>;
  getMySettings(): Promise<SettingsResponse>;
  setMySettings(rollInputMode: string): Promise<void>;
  getRoomRoster(roomId: string): Promise<RosterEntryResponse[]>;
  getTestRoom(): Promise<{ roomId: string | null }>;
  getActiveRound(roomId: string): Promise<{ round: RoundSummaryResponse | null }>;
  getTodaysModifiers(playerIds: string[]): Promise<PlayerModifierResponse[]>;
  getRound(roundId: string): Promise<RoundSummaryResponse>;
  getRoundHasAnyRolls(roundId: string): Promise<{ hasAnyRolls: boolean }>;
  getLayerRollers(roundId: string, layer: number): Promise<LayerRollersResponse>;
  listRecentRounds(limit: number): Promise<RecentRoundResponse[]>;
  getSpellCardCatalog(): Promise<CatalogCardResponse[]>;
  getInDeckSpellCards(roomId: string): Promise<InDeckCardResponse[]>;
  getPlayerSpellCollection(playerId: string): Promise<CollectionCardResponse[]>;
  getCupsMadeLeaderboard(window: StatsWindowParam): Promise<CupsMadeEntryResponse[]>;
  getRoundsLostLeaderboard(window: StatsWindowParam): Promise<RoundsLostEntryResponse[]>;
  getLossPercentageLeaderboard(window: StatsWindowParam): Promise<LossPercentageEntryResponse[]>;
  getModifierPeakLeaderboard(window: StatsWindowParam): Promise<ModifierPeakEntryResponse[]>;
  getRoomHistory(): Promise<RoomHistoryEntryResponse[]>;
  getRoomRounds(roomId: string): Promise<RoomRoundEntryResponse[]>;
  getRoomAdjustments(roomId: string): Promise<RoomAdjustmentEntryResponse[]>;
  getBrewRatingAverage(playerId: string, window: StatsWindowParam): Promise<{ averageScore: number | string | null }>;
}

function query(params: Record<string, string | number | boolean | string[] | undefined>): string {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value === undefined) continue;
    for (const v of Array.isArray(value) ? value : [value]) search.append(key, String(v));
  }
  const text = search.toString();
  return text ? `?${text}` : "";
}

export function createApiClient(
  baseUrl: string,
  getToken: () => Promise<string | null>,
  fetchImpl: typeof fetch = fetch,
): ApiClient {
  async function call(method: string, path: string, body?: unknown): Promise<Response> {
    const token = await getToken();
    if (!token) throw new Error("API call needs a signed-in session");
    const res = await fetchImpl(`${baseUrl.replace(/\/+$/, "")}${path}`, {
      method,
      headers: {
        Authorization: `Bearer ${token}`,
        Accept: "application/json",
        ...(body === undefined ? {} : { "Content-Type": "application/json" }),
      },
      ...(body === undefined ? {} : { body: JSON.stringify(body) }),
      cache: "no-store",
    });
    if (!res.ok) {
      const problem = await res.json().catch(() => null);
      throw new ApiError(path, res.status, problem?.code, problem?.detail, problem?.title);
    }
    return res;
  }
  async function get<T>(path: string): Promise<T> {
    return (await (await call("GET", path)).json()) as T;
  }
  return {
    submitBrewRating: async (roundId, score) =>
      (await (await call("PUT", `/brew-ratings/${roundId}`, { score })).json()) as RatingIdResponse,
    withdrawBrewRating: async (roundId) => {
      await call("DELETE", `/brew-ratings/${roundId}`);
    },
    rateSpellCard: async (cardId, score) =>
      (await (await call("PUT", `/spell-card-ratings/${cardId}`, { score })).json()) as RatingIdResponse,
    withdrawSpellCardRating: async (cardId) => {
      await call("DELETE", `/spell-card-ratings/${cardId}`);
    },
    submitOrder: async (roundId, drinkType) => {
      await call("PUT", `/rounds/${roundId}/order`, { drinkType });
    },
    logModifierAdjustment: async (targetPlayerId, delta, reason) =>
      (await (await call("POST", "/modifier-adjustments", { targetPlayerId, delta, reason })).json()) as AdjustmentIdResponse,
    deleteModifierAdjustment: async (adjustmentId) => {
      await call("DELETE", `/modifier-adjustments/${adjustmentId}`);
    },
    adminDeleteModifierAdjustment: async (adjustmentId, reason) => {
      await call("POST", `/modifier-adjustments/${adjustmentId}/admin-delete`, { reason });
    },
    getRoomModifierAdjustments: (roomId) =>
      get<RoomModifierAdjustmentRow[]>(`/rooms/${encodeURIComponent(roomId)}/modifier-adjustments`),
    listRecentModifierAdjustments: (limit) =>
      get<RecentModifierAdjustmentRow[]>(`/modifier-adjustments/recent?limit=${encodeURIComponent(String(limit))}`),
    getModifierBreakdown: (roomId, playerId) =>
      get<ModifierBreakdownResponse>(
        `/rooms/${encodeURIComponent(roomId)}/players/${encodeURIComponent(playerId)}/modifier-breakdown`,
      ),
    advanceLayer: async (roundId) =>
      (await (await call("POST", `/rounds/${roundId}/advance`)).json()) as AdvanceOutcomeResponse,
    finalizeLayer: async (roundId) =>
      (await (await call("POST", `/rounds/${roundId}/finalize`)).json()) as AdvanceOutcomeResponse,
    getRoomView: (roomId) => get<RoomViewResponse>(`/rooms/${encodeURIComponent(roomId)}/view`),
    enterTodaysRoom: async () => (await (await call("POST", "/rooms/today/entry")).json()) as EnterRoomResponse,
    setActingAs: async (targetPlayerId) => {
      await call("PUT", "/acting-as", { targetPlayerId });
    },
    getRoundRecap: (roundId) => get<RoundRecapResponse>(`/rounds/${roundId}/recap`),
    startRound: async (roomId) =>
      (await (await call("POST", "/rounds", { roomId: roomId ?? null })).json()) as StartRoundResponse,
    declareIn: async (roundId) => (await (await call("POST", `/rounds/${roundId}/declaration`)).json()) as CommandResponse,
    declareInLate: async (roundId) => (await (await call("POST", `/rounds/${roundId}/declaration/late`)).json()) as CommandResponse,
    withdrawDeclaration: async (roundId) => (await (await call("DELETE", `/rounds/${roundId}/declaration`)).json()) as CommandResponse,
    closeRound: async (roundId) => (await (await call("POST", `/rounds/${roundId}/close`)).json()) as CommandResponse,
    cancelRound: async (roundId) => (await (await call("POST", `/rounds/${roundId}/cancel`)).json()) as CommandResponse,
    excludeRoundParticipant: async (roundId, playerId, layer) =>
      (await (await call("POST", `/rounds/${roundId}/exclusions`, { playerId, layer })).json()) as CommandResponse,
    confirmRoundReplay: async (roundId) => (await (await call("POST", `/rounds/${roundId}/replay/confirm`)).json()) as CommandResponse,
    declineRoundReplay: async (roundId) => (await (await call("POST", `/rounds/${roundId}/replay/decline`)).json()) as CommandResponse,
    submitRoll: async (roundId) => (await (await call("POST", `/rounds/${roundId}/rolls`)).json()) as RollResponse,
    submitManualRoll: async (roundId, value) =>
      (await (await call("POST", `/rounds/${roundId}/rolls/manual`, { value })).json()) as RollResponse,
    submitRollAs: async (roundId, playerId) =>
      (await (await call("POST", `/rounds/${roundId}/rolls/as`, { playerId })).json()) as RollResponse,
    submitManualRollAs: async (roundId, playerId, value) =>
      (await (await call("POST", `/rounds/${roundId}/rolls/manual/as`, { playerId, value })).json()) as RollResponse,
    adminProxyRoll: async (roundId, playerId, value) =>
      (await (await call("POST", `/rounds/${roundId}/rolls/proxy`, { playerId, value })).json()) as RollResponse,
    recordPendingSpellDraw: async (roundId, trigger) =>
      (await (await call("POST", `/rounds/${roundId}/pending-draw`, { trigger })).json()) as CommandResponse,
    drawPendingSpellCard: async (roundId) => (await (await call("POST", `/rounds/${roundId}/draws`)).json()) as DrawResponse,
    drawPendingSpellCardManual: async (roundId, cardId) =>
      (await (await call("POST", `/rounds/${roundId}/draws/manual`, { cardId })).json()) as DrawResponse,
    drawSpellCardAs: async (roundId, trigger, playerId, cardId) =>
      (await (await call("POST", `/rounds/${roundId}/draws/as`, { trigger, playerId, cardId: cardId ?? null })).json()) as DrawResponse,
    castSpellCard: async (roundId, options) =>
      (await (
        await call("POST", `/rounds/${roundId}/casts`, {
          targetPlayerId: options.targetPlayerId ?? null,
          chosenPlayerIds: options.chosenPlayerIds ?? null,
          declaredNumber: options.declaredNumber ?? null,
          invokedCardName: options.invokedCardName ?? null,
        })
      ).json()) as CastResponse,
    setSpellCastTarget: async (roundId, castId, targetPlayerId) =>
      (await (await call("PUT", `/rounds/${roundId}/casts/${castId}/target`, { targetPlayerId })).json()) as CommandResponse,
    endActiveEffect: async (roundId, effectId) =>
      (await (await call("POST", `/rounds/${roundId}/active-effects/${effectId}/end`)).json()) as CommandResponse,
    resolvePendingSpellDieInApp: async (roundId, castId) =>
      (await (await call("POST", `/rounds/${roundId}/casts/${castId}/die/roll`)).json()) as DieRollResponse,
    resolvePendingSpellDieManual: async (roundId, castId, value) =>
      (await (await call("PUT", `/rounds/${roundId}/casts/${castId}/die`, { value })).json()) as CommandResponse,
    setTeaPartyRevoltTarget: async (roundId, targetPlayerId) =>
      (await (await call("PUT", `/rounds/${roundId}/revolt-pick`, { targetPlayerId })).json()) as CommandResponse,
    spendCourageToken: async (roundId) =>
      (await (await call("POST", `/rounds/${roundId}/courage-tokens/spend`)).json()) as SpendResponse,
    passReactionWindow: async (roundId) =>
      (await (await call("POST", `/rounds/${roundId}/reaction-window/pass`)).json()) as WindowResponse,
    voteSkipReactionWindow: async (roundId) =>
      (await (await call("POST", `/rounds/${roundId}/reaction-window/skip-vote`)).json()) as WindowResponse,
    timeOutReactionWindow: async (roundId) =>
      (await (await call("POST", `/rounds/${roundId}/reaction-window/time-out`)).json()) as TimeOutResponse,
    closeReactionWindow: async (roundId, windowId) =>
      (await (await call("POST", `/rounds/${roundId}/reaction-windows/${windowId}/close`)).json()) as WindowResponse,
    castReactionSpellCard: async (roundId, options) =>
      (await (
        await call("POST", `/rounds/${roundId}/reaction-casts`, {
          targetPlayerId: options.targetPlayerId ?? null,
          targetCastId: options.targetCastId ?? null,
          spendAmount: options.spendAmount ?? null,
        })
      ).json()) as ReactionCastResponse,
    resolveCardSwap: async (roomId, keepNew) =>
      (await (await call("POST", `/rooms/${roomId}/card-swap`, { keepNew })).json()) as CardSwapResponse,
    adminGetCardAssignments: () => get<AdminCardAssignmentRow[]>("/admin/card-assignments"),
    adminAllocateSpellCard: async (cardId, playerId, markChoice) =>
      (await (await call("POST", `/admin/cards/${cardId}/allocation`, { playerId, markChoice })).json()) as AdminAllocationResponse,
    adminUnassignSpellCard: async (cardId, instanceId) => {
      const query = instanceId ? `?instanceId=${encodeURIComponent(instanceId)}` : "";
      await call("DELETE", `/admin/cards/${cardId}/allocation${query}`);
    },
    adminDeleteRound: async (roundId, reason) =>
      (await (await call("POST", `/rounds/${roundId}/admin-delete`, { reason })).json()) as CommandResponse,
    endTestSession: async () => (await (await call("POST", "/test-room/end-session")).json()) as CommandResponse,
    adminListWhitelist: () => get("/admin/whitelist"),
    adminAddToWhitelist: async (emails) =>
      (await (await call("POST", "/admin/whitelist", { emails })).json()) as AddToWhitelistResponse,
    adminRemoveFromWhitelist: async (email) => {
      await call("DELETE", `/admin/whitelist/${encodeURIComponent(email)}`);
    },
    adminBackfillRound: async (participantIds, layers) =>
      (await (await call("POST", "/rounds/backfill", { participantIds, layers })).json()) as BackfillResponse,
    getPlayer: (playerId) => get(`/players/${encodeURIComponent(playerId)}`),
    listPlayers: ({ isTest, ids }) => get(`/players${query({ isTest, ids })}`),
    getUsualDrinks: (playerId) => get(`/players/${encodeURIComponent(playerId)}/usual-drinks`),
    setMyUsualDrink: async (drinkType, drink) => {
      await call("PUT", `/me/usual-drinks/${encodeURIComponent(drinkType)}`, drink);
    },
    getMySettings: () => get("/me/settings"),
    setMySettings: async (rollInputMode) => {
      await call("PUT", "/me/settings", { rollInputMode });
    },
    getRoomRoster: (roomId) => get(`/rooms/${roomId}/roster`),
    getTestRoom: () => get("/rooms/test"),
    getActiveRound: (roomId) => get(`/rooms/${roomId}/active-round`),
    getTodaysModifiers: (playerIds) => get(`/rooms/today/modifiers${query({ ids: playerIds })}`),
    getRound: (roundId) => get(`/rounds/${roundId}`),
    getRoundHasAnyRolls: (roundId) => get(`/rounds/${roundId}/has-rolls`),
    getLayerRollers: (roundId, layer) => get(`/rounds/${roundId}/layers/${layer}/rollers`),
    listRecentRounds: (limit) => get(`/rounds/recent${query({ limit })}`),
    getSpellCardCatalog: () => get("/spell-cards"),
    getInDeckSpellCards: (roomId) => get(`/rooms/${roomId}/in-deck-spell-cards`),
    getPlayerSpellCollection: (playerId) => get(`/players/${encodeURIComponent(playerId)}/spell-collection`),
    getCupsMadeLeaderboard: (window) => get(`/stats/cups-made${query({ window })}`),
    getRoundsLostLeaderboard: (window) => get(`/stats/rounds-lost${query({ window })}`),
    getLossPercentageLeaderboard: (window) => get(`/stats/loss-percentage${query({ window })}`),
    getModifierPeakLeaderboard: (window) => get(`/stats/modifier-peak${query({ window })}`),
    getRoomHistory: () => get("/stats/rooms"),
    getRoomRounds: (roomId) => get(`/stats/rooms/${roomId}/rounds`),
    getRoomAdjustments: (roomId) => get(`/stats/rooms/${roomId}/adjustments`),
    getBrewRatingAverage: (playerId, window) =>
      get(`/stats/brew-rating/${encodeURIComponent(playerId)}${query({ window })}`),
  };
}

export function apiClientFor(supabase: SupabaseClient): ApiClient {
  const base = process.env.NEXT_PUBLIC_API_URL;
  if (!base) throw new Error("NEXT_PUBLIC_API_URL must be set to use a ported (API) path.");
  return createApiClient(base, async () => (await supabase.auth.getSession()).data.session?.access_token ?? null);
}
