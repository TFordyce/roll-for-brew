import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient, type CastOptions } from "@/lib/api/client";
import { useApiForRound } from "./rounds";

export type PendingCast = {
  castId: string;
  cardName: string;
  target: "OPPONENT" | "PLAYER" | "WILD";
};

export type ActiveEffectBadge = {
  effectId: string;
  targetPlayerId: string;
  cardName: string;
  tier: "common" | "rare" | "epic";
  polarity: "positive" | "negative" | null;
  roundsRemaining: number;
};

export type DispellableEffect = {
  effectId: string;
  targetPlayerId: string;
  targetDisplayName: string;
  cardName: string;
  tier: "common" | "rare" | "epic";
};

export type PendingSpellDie = {
  castId: string;
  cardName: string;
  dice: string;
};

// The casting commands, the Pending Spell Die resolvers and the Revolt pick go to the API when their
// port flag is on for the round's room (Test Room first), and keep their SQL `.rpc` otherwise: the
// rollback. Flags: docs/port/spell-casting-bridges.md (slice 5a) and spell-dice-bridges.md (slice 5b).
type ApiFactory = () => ApiClient;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

export async function castSpellCard(
  supabase: SupabaseClient,
  roundId: string,
  options: CastOptions = {},
  api: ApiFactory = defaultApi(supabase),
): Promise<string> {
  if (await useApiForRound(supabase, "castSpellCard", roundId)) {
    return (await api().castSpellCard(roundId, options)).castId as string;
  }
  const { data, error } = await supabase.rpc("cast_spell_card", {
    p_round_id: roundId,
    p_target_player_id: options.targetPlayerId ?? null,
    p_chosen_player_ids: options.chosenPlayerIds ?? null,
    p_declared_number: options.declaredNumber ?? null,
    p_invoked_card_name: options.invokedCardName ?? null,
  });
  if (error) throw error;
  return data as string;
}

export async function setSpellCastTarget(
  supabase: SupabaseClient,
  roundId: string,
  castId: string,
  targetPlayerId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  if (await useApiForRound(supabase, "setSpellCastTarget", roundId)) {
    await api().setSpellCastTarget(roundId, castId, targetPlayerId);
    return;
  }
  const { error } = await supabase.rpc("set_spell_cast_target", {
    p_cast_id: castId,
    p_target_player_id: targetPlayerId,
  });
  if (error) throw error;
}

export async function setTeaPartyRevoltTarget(
  supabase: SupabaseClient,
  roundId: string,
  targetPlayerId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  if (await useApiForRound(supabase, "setTeaPartyRevoltTarget", roundId)) {
    await api().setTeaPartyRevoltTarget(roundId, targetPlayerId);
    return;
  }
  const { error } = await supabase.rpc("set_tea_party_revolt_target", {
    p_round_id: roundId,
    p_target_player_id: targetPlayerId,
  });
  if (error) throw error;
}

export type CompelledCast = {
  castingTime: "A" | "R";
  cardName: string;
  brewmageddonCasterId: string;
};

export async function endActiveEffect(
  supabase: SupabaseClient,
  roundId: string,
  effectId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  if (await useApiForRound(supabase, "endActiveEffect", roundId)) {
    await api().endActiveEffect(roundId, effectId);
    return;
  }
  const { error } = await supabase.rpc("end_active_effect", {
    p_round_id: roundId,
    p_effect_id: effectId,
  });
  if (error) throw error;
}

export async function resolvePendingSpellDieInApp(
  supabase: SupabaseClient,
  roundId: string,
  castId: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<number> {
  if (await useApiForRound(supabase, "resolvePendingSpellDieInApp", roundId)) {
    return (await api().resolvePendingSpellDieInApp(roundId, castId)).value;
  }
  const { data, error } = await supabase.rpc("resolve_pending_spell_die_in_app", { p_cast_id: castId });
  if (error) throw error;
  return data as number;
}

export async function resolvePendingSpellDieManual(
  supabase: SupabaseClient,
  roundId: string,
  castId: string,
  value: number,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  if (await useApiForRound(supabase, "resolvePendingSpellDieManual", roundId)) {
    await api().resolvePendingSpellDieManual(roundId, castId, value);
    return;
  }
  const { error } = await supabase.rpc("resolve_pending_spell_die_manual", {
    p_cast_id: castId,
    p_value: value,
  });
  if (error) throw error;
}
