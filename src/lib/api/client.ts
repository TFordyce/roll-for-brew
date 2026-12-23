import type { SupabaseClient } from "@supabase/supabase-js";
import type { components, paths } from "./schema";

type Schema<K extends keyof components["schemas"]> = components["schemas"][K];
type OptionalFields<T> = { [K in keyof T]?: Exclude<T[K], null> };

type Json<P extends keyof paths> = paths[P] extends { get: { responses: { 200: { content: { "application/json": infer T } } } } }
  ? T
  : never;

type PostJson<P extends keyof paths> = paths[P] extends { post: { responses: { 200: { content: { "application/json": infer T } } } } }
  ? T
  : never;

type PutJson<P extends keyof paths> = paths[P] extends { put: { responses: { 200: { content: { "application/json": infer T } } } } }
  ? T
  : never;

type EnterRoomResponse = PostJson<"/rooms/today/entry">;
type RatingIdResponse = PutJson<"/brew-ratings/{roundId}">;
type AdjustmentIdResponse = PostJson<"/modifier-adjustments">;
type StartRoundResponse = PostJson<"/rounds">;
type BackfillResponse = PostJson<"/rounds/backfill">;

export type RoomModifierAdjustmentRow = Json<"/rooms/{roomId}/modifier-adjustments">[number];
export type RecentModifierAdjustmentRow = Json<"/modifier-adjustments/recent">[number];
export type ModifierBreakdownResponse = Json<"/rooms/{roomId}/players/{playerId}/modifier-breakdown">;

// The advance/finalize endpoints return SQL's own outcome jsonb unchanged (the
// shadow passes SQL's payload through); callers map it with toLayerOutcome.
export type AdvanceOutcomeResponse = PostJson<"/rounds/{roundId}/advance">;
export type RoomViewResponse = Json<"/rooms/{roomId}/view">;
export type RoundRecapResponse = Json<"/rounds/{roundId}/recap">;

/** `version` is the bumped rooms.version, or null when the command changed nothing. */
export type CommandResponse = PostJson<"/rounds/{roundId}/close">;

/** A roll submission's answer: the value that was recorded, and the bumped rooms.version. */
export type RollResponse = Schema<"RollResponse">;

/** A spell draw's answer: the drawn instance (null when nothing was drawn) and the bumped rooms.version. */
export type DrawResponse = Schema<"DrawResponse">;

/** A cast's answer: its first cast row (null for a card that wrote none) and the bumped rooms.version. */
export type CastResponse = Schema<"CastResponse">;

/** A server-rolled Pending Spell Die: its raw total and the bumped rooms.version. */
export type DieRollResponse = Schema<"DieRollResponse">;

/** A Courage Token spend: the spend's cast row (a Pending Spell Die) and the bumped rooms.version. */
export type SpendResponse = Schema<"SpendResponse">;

/** A Reaction Window pass, Skip vote or stall-recovery close: whether the window closed, and the bumped rooms.version. */
export type WindowResponse = Schema<"WindowResponse">;

/** The stall backstop: who was auto-passed (empty when no window was open), and the bumped rooms.version. */
export type TimeOutResponse = Schema<"TimeOutResponse">;

/** `castId` is the cast's first row, or null for a card that wrote none. */
export type ReactionCastResponse = Schema<"ReactionCastResponse">;

/** `closedRoundId` is the round whose Reaction Window this swap closed, or null. */
export type CardSwapResponse = Schema<"CardSwapResponse">;

export type ReactionCastOptions = OptionalFields<Schema<"ReactionCastRequest">>;
export type CastOptions = OptionalFields<Schema<"CastRequest">>;

export type AdminCardAssignmentRow = Json<"/admin/card-assignments">[number];
export type AdminAllocationResponse = PostJson<"/admin/cards/{cardId}/allocation">;
export type WhitelistEntryResponse = Json<"/admin/whitelist">[number];
export type AddToWhitelistResponse = PostJson<"/admin/whitelist">;

export type PlayerResponse = Json<"/players/{playerId}">;
export type UsualDrinkResponse = Json<"/players/{playerId}/usual-drinks">[number];
export type SettingsResponse = Json<"/me/settings">;
export type RosterEntryResponse = Json<"/rooms/{roomId}/roster">[number];
export type RoundSummaryResponse = Json<"/rounds/{roundId}">;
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
  getBrewRatingAverage(playerId: string, window: StatsWindowParam): Promise<Json<"/stats/brew-rating/{playerId}">>;
}

const seg = encodeURIComponent;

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

  async function json<T>(method: string, path: string, body?: unknown): Promise<T> {
    return (await (await call(method, path, body)).json()) as T;
  }

  async function send(method: string, path: string, body?: unknown): Promise<void> {
    await call(method, path, body);
  }

  const get = <T>(path: string) => json<T>("GET", path);
  const post = <T>(path: string, body?: unknown) => json<T>("POST", path, body);
  const put = <T>(path: string, body?: unknown) => json<T>("PUT", path, body);
  const del = <T>(path: string) => json<T>("DELETE", path);

  return {
    submitBrewRating: (roundId, score) => put(`/brew-ratings/${seg(roundId)}`, { score }),
    withdrawBrewRating: (roundId) => send("DELETE", `/brew-ratings/${seg(roundId)}`),
    rateSpellCard: (cardId, score) => put(`/spell-card-ratings/${seg(cardId)}`, { score }),
    withdrawSpellCardRating: (cardId) => send("DELETE", `/spell-card-ratings/${seg(cardId)}`),
    submitOrder: (roundId, drinkType) => send("PUT", `/rounds/${seg(roundId)}/order`, { drinkType }),
    logModifierAdjustment: (targetPlayerId, delta, reason) =>
      post("/modifier-adjustments", { targetPlayerId, delta, reason }),
    deleteModifierAdjustment: (adjustmentId) => send("DELETE", `/modifier-adjustments/${seg(adjustmentId)}`),
    adminDeleteModifierAdjustment: (adjustmentId, reason) =>
      send("POST", `/modifier-adjustments/${seg(adjustmentId)}/admin-delete`, { reason }),
    getRoomModifierAdjustments: (roomId) => get(`/rooms/${seg(roomId)}/modifier-adjustments`),
    listRecentModifierAdjustments: (limit) => get(`/modifier-adjustments/recent${query({ limit })}`),
    getModifierBreakdown: (roomId, playerId) =>
      get(`/rooms/${seg(roomId)}/players/${seg(playerId)}/modifier-breakdown`),
    advanceLayer: (roundId) => post(`/rounds/${seg(roundId)}/advance`),
    finalizeLayer: (roundId) => post(`/rounds/${seg(roundId)}/finalize`),
    getRoomView: (roomId) => get(`/rooms/${seg(roomId)}/view`),
    enterTodaysRoom: () => post("/rooms/today/entry"),
    setActingAs: (targetPlayerId) => send("PUT", "/acting-as", { targetPlayerId }),
    getRoundRecap: (roundId) => get(`/rounds/${seg(roundId)}/recap`),
    startRound: (roomId) => post("/rounds", { roomId: roomId ?? null }),
    declareIn: (roundId) => post(`/rounds/${seg(roundId)}/declaration`),
    declareInLate: (roundId) => post(`/rounds/${seg(roundId)}/declaration/late`),
    withdrawDeclaration: (roundId) => del(`/rounds/${seg(roundId)}/declaration`),
    closeRound: (roundId) => post(`/rounds/${seg(roundId)}/close`),
    cancelRound: (roundId) => post(`/rounds/${seg(roundId)}/cancel`),
    excludeRoundParticipant: (roundId, playerId, layer) =>
      post(`/rounds/${seg(roundId)}/exclusions`, { playerId, layer }),
    confirmRoundReplay: (roundId) => post(`/rounds/${seg(roundId)}/replay/confirm`),
    declineRoundReplay: (roundId) => post(`/rounds/${seg(roundId)}/replay/decline`),
    submitRoll: (roundId) => post(`/rounds/${seg(roundId)}/rolls`),
    submitManualRoll: (roundId, value) => post(`/rounds/${seg(roundId)}/rolls/manual`, { value }),
    submitRollAs: (roundId, playerId) => post(`/rounds/${seg(roundId)}/rolls/as`, { playerId }),
    submitManualRollAs: (roundId, playerId, value) =>
      post(`/rounds/${seg(roundId)}/rolls/manual/as`, { playerId, value }),
    adminProxyRoll: (roundId, playerId, value) => post(`/rounds/${seg(roundId)}/rolls/proxy`, { playerId, value }),
    recordPendingSpellDraw: (roundId, trigger) => post(`/rounds/${seg(roundId)}/pending-draw`, { trigger }),
    drawPendingSpellCard: (roundId) => post(`/rounds/${seg(roundId)}/draws`),
    drawPendingSpellCardManual: (roundId, cardId) => post(`/rounds/${seg(roundId)}/draws/manual`, { cardId }),
    drawSpellCardAs: (roundId, trigger, playerId, cardId) =>
      post(`/rounds/${seg(roundId)}/draws/as`, { trigger, playerId, cardId: cardId ?? null }),
    castSpellCard: (roundId, options) =>
      post(`/rounds/${seg(roundId)}/casts`, {
        targetPlayerId: options.targetPlayerId ?? null,
        chosenPlayerIds: options.chosenPlayerIds ?? null,
        declaredNumber: options.declaredNumber ?? null,
        invokedCardName: options.invokedCardName ?? null,
      }),
    setSpellCastTarget: (roundId, castId, targetPlayerId) =>
      put(`/rounds/${seg(roundId)}/casts/${seg(castId)}/target`, { targetPlayerId }),
    endActiveEffect: (roundId, effectId) => post(`/rounds/${seg(roundId)}/active-effects/${seg(effectId)}/end`),
    resolvePendingSpellDieInApp: (roundId, castId) => post(`/rounds/${seg(roundId)}/casts/${seg(castId)}/die/roll`),
    resolvePendingSpellDieManual: (roundId, castId, value) =>
      put(`/rounds/${seg(roundId)}/casts/${seg(castId)}/die`, { value }),
    setTeaPartyRevoltTarget: (roundId, targetPlayerId) =>
      put(`/rounds/${seg(roundId)}/revolt-pick`, { targetPlayerId }),
    spendCourageToken: (roundId) => post(`/rounds/${seg(roundId)}/courage-tokens/spend`),
    passReactionWindow: (roundId) => post(`/rounds/${seg(roundId)}/reaction-window/pass`),
    voteSkipReactionWindow: (roundId) => post(`/rounds/${seg(roundId)}/reaction-window/skip-vote`),
    timeOutReactionWindow: (roundId) => post(`/rounds/${seg(roundId)}/reaction-window/time-out`),
    closeReactionWindow: (roundId, windowId) =>
      post(`/rounds/${seg(roundId)}/reaction-windows/${seg(windowId)}/close`),
    castReactionSpellCard: (roundId, options) =>
      post(`/rounds/${seg(roundId)}/reaction-casts`, {
        targetPlayerId: options.targetPlayerId ?? null,
        targetCastId: options.targetCastId ?? null,
        spendAmount: options.spendAmount ?? null,
      }),
    resolveCardSwap: (roomId, keepNew) => post(`/rooms/${seg(roomId)}/card-swap`, { keepNew }),
    adminGetCardAssignments: () => get("/admin/card-assignments"),
    adminAllocateSpellCard: (cardId, playerId, markChoice) =>
      post(`/admin/cards/${seg(cardId)}/allocation`, { playerId, markChoice }),
    adminUnassignSpellCard: (cardId, instanceId) =>
      send("DELETE", `/admin/cards/${seg(cardId)}/allocation${query({ instanceId })}`),
    adminDeleteRound: (roundId, reason) => post(`/rounds/${seg(roundId)}/admin-delete`, { reason }),
    endTestSession: () => post("/test-room/end-session"),
    adminListWhitelist: () => get("/admin/whitelist"),
    adminAddToWhitelist: (emails) => post("/admin/whitelist", { emails }),
    adminRemoveFromWhitelist: (email) => send("DELETE", `/admin/whitelist/${seg(email)}`),
    adminBackfillRound: (participantIds, layers) => post("/rounds/backfill", { participantIds, layers }),
    getPlayer: (playerId) => get(`/players/${seg(playerId)}`),
    listPlayers: ({ isTest, ids }) => get(`/players${query({ isTest, ids })}`),
    getUsualDrinks: (playerId) => get(`/players/${seg(playerId)}/usual-drinks`),
    setMyUsualDrink: (drinkType, drink) => send("PUT", `/me/usual-drinks/${seg(drinkType)}`, drink),
    getMySettings: () => get("/me/settings"),
    setMySettings: (rollInputMode) => send("PUT", "/me/settings", { rollInputMode }),
    getRoomRoster: (roomId) => get(`/rooms/${seg(roomId)}/roster`),
    getTestRoom: () => get("/rooms/test"),
    getActiveRound: (roomId) => get(`/rooms/${seg(roomId)}/active-round`),
    getTodaysModifiers: (playerIds) => get(`/rooms/today/modifiers${query({ ids: playerIds })}`),
    getRound: (roundId) => get(`/rounds/${seg(roundId)}`),
    getRoundHasAnyRolls: (roundId) => get(`/rounds/${seg(roundId)}/has-rolls`),
    listRecentRounds: (limit) => get(`/rounds/recent${query({ limit })}`),
    getSpellCardCatalog: () => get("/spell-cards"),
    getInDeckSpellCards: (roomId) => get(`/rooms/${seg(roomId)}/in-deck-spell-cards`),
    getPlayerSpellCollection: (playerId) => get(`/players/${seg(playerId)}/spell-collection`),
    getCupsMadeLeaderboard: (window) => get(`/stats/cups-made${query({ window })}`),
    getRoundsLostLeaderboard: (window) => get(`/stats/rounds-lost${query({ window })}`),
    getLossPercentageLeaderboard: (window) => get(`/stats/loss-percentage${query({ window })}`),
    getModifierPeakLeaderboard: (window) => get(`/stats/modifier-peak${query({ window })}`),
    getRoomHistory: () => get("/stats/rooms"),
    getRoomRounds: (roomId) => get(`/stats/rooms/${seg(roomId)}/rounds`),
    getRoomAdjustments: (roomId) => get(`/stats/rooms/${seg(roomId)}/adjustments`),
    getBrewRatingAverage: (playerId, window) => get(`/stats/brew-rating/${seg(playerId)}${query({ window })}`),
  };
}

export function requireApiBaseUrl(): string {
  const base = process.env.NEXT_PUBLIC_API_URL;
  if (!base) throw new Error("NEXT_PUBLIC_API_URL must be set to use a ported (API) path.");
  return base;
}

export function apiClientFor(supabase: SupabaseClient): ApiClient {
  return createApiClient(requireApiBaseUrl(), async () => (await supabase.auth.getSession()).data.session?.access_token ?? null);
}
