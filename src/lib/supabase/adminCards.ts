import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, apiClientFor, type ApiClient } from "@/lib/api/client";
import { isPortEnabled } from "@/lib/api/portFlags";

// Slice 8 (#563): the admin card page goes to the API when its port flag is on. The deck is
// global, so these flags have no room: each reads the global row only. An API refusal is rethrown
// in the `.rpc` error's shape (RFBnn `code`, `message`, `details`) so the actions read either.
// Flags: docs/port/admin-command-bridges.md.
type ApiFactory = () => ApiClient;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

const SQL_STATE: Record<string, string> = {
  card_already_held: "RFB07",
  player_already_holds_card: "RFB08",
  card_not_assigned: "RFB09",
  stale_biscuit_choice_required: "RFB57",
  stale_biscuit_mark_gone: "RFB58",
};

/** An API refusal as the `.rpc` error the actions already handle. RFB57's detail is the
 * beneficiary's id, as SQL's was; its message is generic, since the API sends no name. */
function asRpcError(error: unknown): unknown {
  if (!(error instanceof ApiError) || !error.code || !SQL_STATE[error.code]) return error;
  const code = SQL_STATE[error.code]!;
  const message = code === "RFB57" ? "that player has a live Stale Biscuit mark" : (error.detail ?? "");
  return { code, message, details: error.detail ?? "" };
}

export type CardAssignment = {
  cardId: string;
  name: string;
  tier: "common" | "rare" | "epic";
  instanceId: string;
  location: "in_deck" | "held" | "pending_swap";
  heldByPlayerId: string | null;
  heldByDisplayName: string | null;
  heldByEmail: string | null;
  /** A Test Room copy (#644), made by allocating to a Test Player. Always false on the `.rpc` path. */
  isTestCopy: boolean;
};

export async function getCardAssignments(
  supabase: SupabaseClient,
  api: ApiFactory = defaultApi(supabase),
): Promise<CardAssignment[]> {
  if (await isPortEnabled(supabase, "adminGetCardAssignments")) {
    return (await api().adminGetCardAssignments()).map((row) => ({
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
  const { data, error } = await supabase.rpc("admin_get_card_assignments");
  if (error) throw error;

  return ((data ?? []) as {
    card_id: string;
    name: string;
    tier: "common" | "rare" | "epic";
    instance_id: string;
    location: "in_deck" | "held" | "pending_swap";
    held_by_player: string | null;
    held_by_display_name: string | null;
    held_by_email: string | null;
  }[]).map((row) => ({
    cardId: row.card_id,
    name: row.name,
    tier: row.tier,
    instanceId: row.instance_id,
    location: row.location,
    heldByPlayerId: row.held_by_player,
    heldByDisplayName: row.held_by_display_name,
    heldByEmail: row.held_by_email,
    isTestCopy: false,
  }));
}

export type MarkChoice = "target" | "beneficiary";

export type DrawRedirectOutcome = "redirected" | "fizzled";

export type AllocationResult = {
  recipientPlayerId: string;
  drawRedirectOutcome: DrawRedirectOutcome | null;
  /** The card went to a Test Player as a new test copy (#644); the real card was not touched. */
  isTestCopy: boolean;
};

export async function allocateSpellCard(
  supabase: SupabaseClient,
  cardId: string,
  playerId: string,
  markChoice?: MarkChoice,
  api: ApiFactory = defaultApi(supabase),
): Promise<AllocationResult> {
  if (await isPortEnabled(supabase, "adminAllocateSpellCard")) {
    try {
      const res = await api().adminAllocateSpellCard(cardId, playerId, markChoice ?? null);
      return {
        recipientPlayerId: res.recipientPlayerId,
        drawRedirectOutcome: (res.drawRedirectOutcome ?? null) as DrawRedirectOutcome | null,
        isTestCopy: res.isTestCopy,
      };
    } catch (error) {
      throw asRpcError(error);
    }
  }
  const { data, error } = await supabase.rpc("admin_allocate_spell_card", {
    p_card_id: cardId,
    p_player_id: playerId,
    p_mark_choice: markChoice ?? null,
  });
  if (error) throw error;

  const [row] = (data ?? []) as { recipient_player_id: string; draw_redirect_outcome: DrawRedirectOutcome | null }[];
  return { recipientPlayerId: row!.recipient_player_id, drawRedirectOutcome: row!.draw_redirect_outcome, isTestCopy: false };
}

/** `instanceId` names one instance, as a test copy needs (#644); without it the card's real
 * instance is unassigned. The `.rpc` path takes only the card. */
export async function unassignSpellCard(
  supabase: SupabaseClient,
  cardId: string,
  instanceId?: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  if (await isPortEnabled(supabase, "adminUnassignSpellCard")) {
    try {
      await api().adminUnassignSpellCard(cardId, instanceId);
      return;
    } catch (error) {
      throw asRpcError(error);
    }
  }
  const { error } = await supabase.rpc("admin_unassign_spell_card", { p_card_id: cardId });
  if (error) throw error;
}
