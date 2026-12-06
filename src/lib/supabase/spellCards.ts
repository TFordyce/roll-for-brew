import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient, type DrawResponse } from "@/lib/api/client";

export type HeldSpellCard = {
  instanceId: string;
  location: "held" | "pending_swap";
  cardName: string;
  castingTime: "A" | "R";
  target: "SELF" | "OPPONENT" | "PLAYER" | "TABLE" | "CARD" | "WILD" | "CHOSEN_PLAYERS";
  tier: "common" | "rare" | "epic";
  effectText: string;
  effectKind: string | null;
  edition: "4th";
};

// The four draws run on the C# API (spec #533, slice 4). Bridges: docs/port/spell-draws-bridges.md.
type ApiFactory = () => ApiClient;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

type Drawn = { instanceId: string; needsSwapDecision: boolean } | null;

function drawn(res: DrawResponse): Drawn {
  return res.instanceId === null ? null : { instanceId: res.instanceId, needsSwapDecision: res.needsSwapDecision };
}

export async function drawSpellCardAs(
  supabase: SupabaseClient,
  trigger: "nat1" | "nat20",
  roundId: string,
  playerId: string,
  cardId?: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<Drawn> {
  return drawn(await api().drawSpellCardAs(roundId, trigger, playerId, cardId));
}

export async function recordPendingSpellDraw(
  supabase: SupabaseClient,
  roundId: string,
  trigger: "nat1" | "nat20",
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().recordPendingSpellDraw(roundId, trigger);
}

export async function drawPendingSpellCard(
  supabase: SupabaseClient,
  roundId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<Drawn> {
  return drawn(await api().drawPendingSpellCard(roundId));
}

export async function drawPendingSpellCardManual(
  supabase: SupabaseClient,
  roundId: string,
  cardId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<Drawn> {
  return drawn(await api().drawPendingSpellCardManual(roundId, cardId));
}

export async function getSpellCardCatalog(
  supabase: SupabaseClient,
  api: ApiFactory = defaultApi(supabase),
): Promise<{ cardId: string; name: string; tier: "common" | "rare" | "epic"; edition: "4th" }[]> {
  return (await api().getSpellCardCatalog()).map((row) => ({
    cardId: row.cardId,
    name: row.name,
    tier: row.tier as "common" | "rare" | "epic",
    edition: row.edition as "4th",
  }));
}

export type InDeckSpellCard = {
  cardId: string;
  name: string;
  tier: "common" | "rare" | "epic";
  target: "SELF" | "OPPONENT" | "PLAYER" | "TABLE" | "CARD" | "WILD";
  castingTime: "A" | "R";
  edition: "4th";
};

export async function getInDeckSpellCards(
  supabase: SupabaseClient,
  roomId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<InDeckSpellCard[]> {
  return (await api().getInDeckSpellCards(roomId)).map((row) => ({
    cardId: row.cardId,
    name: row.name,
    tier: row.tier as InDeckSpellCard["tier"],
    target: row.target as InDeckSpellCard["target"],
    castingTime: row.castingTime as InDeckSpellCard["castingTime"],
    edition: row.edition as InDeckSpellCard["edition"],
  }));
}

// The keep-or-swap decision runs on the C# API (spec #533, slice 6b). It has no round, so it is
// addressed by room. Bridges: docs/port/reaction-cast-bridges.md.
export async function resolveCardSwap(
  supabase: SupabaseClient,
  keepNew: boolean,
  roomId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<string | null> {
  return (await api().resolveCardSwap(roomId, keepNew)).closedRoundId;
}

export type SpellCollectionCard = {
  cardId: string;
  name: string;
  castingTime: "A" | "R" | null;
  target: "SELF" | "OPPONENT" | "PLAYER" | "TABLE" | "CARD" | "WILD" | "CHOSEN_PLAYERS" | null;
  tier: "common" | "rare" | "epic";
  effectText: string | null;
  drawCount: number;
  myRating: number | null;
  isCastEligible: boolean;
};

export async function getPlayerSpellCollection(
  supabase: SupabaseClient,
  playerId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<SpellCollectionCard[]> {
  return (await api().getPlayerSpellCollection(playerId)).map((row) => ({
    cardId: row.cardId,
    name: row.name,
    castingTime: row.castingTime as SpellCollectionCard["castingTime"],
    target: row.target as SpellCollectionCard["target"],
    tier: row.tier as SpellCollectionCard["tier"],
    effectText: row.effectText,
    drawCount: Number(row.drawCount),
    myRating: row.myRating === null ? null : Number(row.myRating),
    isCastEligible: row.isCastEligible,
  }));
}
