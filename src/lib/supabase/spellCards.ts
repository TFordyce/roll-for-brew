import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient, type DrawResponse } from "@/lib/api/client";
import { isPortEnabled } from "@/lib/api/portFlags";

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
): Promise<{ cardId: string; name: string; tier: "common" | "rare" | "epic"; edition: "4th" }[]> {
  const { data, error } = await supabase
    .from("spell_cards")
    .select("id, name, tier, edition")
    .order("tier")
    .order("name");
  if (error) throw error;

  return (data ?? []).map((row) => ({
    cardId: row.id as string,
    name: row.name as string,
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

export async function getInDeckSpellCards(supabase: SupabaseClient, roomId: string): Promise<InDeckSpellCard[]> {
  const { data, error } = await supabase.rpc("get_in_deck_spell_cards", { p_room_id: roomId });
  if (error) throw error;

  return ((data ?? []) as {
    card_id: string;
    name: string;
    tier: "common" | "rare" | "epic";
    target: "SELF" | "OPPONENT" | "PLAYER" | "TABLE" | "CARD" | "WILD";
    casting_time: "A" | "R";
    edition: "4th";
  }[]).map((row) => ({
    cardId: row.card_id,
    name: row.name,
    tier: row.tier,
    target: row.target,
    castingTime: row.casting_time,
    edition: row.edition,
  }));
}

// Slice 6b (#559): the keep-or-swap decision goes to the API when its port flag is on for the room.
// It has no round, so the flag is read by room (`isPortEnabled`), not `useApiForRound`. With no
// room id it stays on the `.rpc`, as the SQL path then skips the Reaction Window check.
// Flags: docs/port/reaction-cast-bridges.md.
export async function resolveCardSwap(
  supabase: SupabaseClient,
  keepNew: boolean,
  roomId?: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<string | null> {
  if (roomId && (await isPortEnabled(supabase, "resolveCardSwap", roomId))) {
    return (await api().resolveCardSwap(roomId, keepNew)).closedRoundId;
  }
  const { data, error } = await supabase.rpc("resolve_card_swap", {
    p_keep_new: keepNew,
    p_room_id: roomId ?? null,
  });
  if (error) throw error;

  return (data as string | null) ?? null;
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
): Promise<SpellCollectionCard[]> {
  const { data, error } = await supabase.rpc("get_player_spell_collection", {
    p_player_id: playerId,
  });
  if (error) throw error;

  return ((data ?? []) as {
    card_id: string;
    name: string;
    casting_time: "A" | "R" | null;
    target: "SELF" | "OPPONENT" | "PLAYER" | "TABLE" | "CARD" | "WILD" | "CHOSEN_PLAYERS" | null;
    tier: "common" | "rare" | "epic";
    effect_text: string | null;
    draw_count: number;
    my_rating: number | null;
    is_cast_eligible: boolean;
  }[]).map((row) => ({
    cardId: row.card_id,
    name: row.name,
    castingTime: row.casting_time,
    target: row.target,
    tier: row.tier,
    effectText: row.effect_text,
    drawCount: row.draw_count,
    myRating: row.my_rating,
    isCastEligible: row.is_cast_eligible,
  }));
}
