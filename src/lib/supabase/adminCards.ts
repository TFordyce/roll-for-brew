import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, apiClientFor, type ApiClient } from "@/lib/api/client";

// Slice 8 (#563, retired at #564): the admin card page calls the C# API only. An API refusal is
// rethrown in the `.rpc` error's old shape (RFBnn `code`, `message`, `details`), which the actions
// still read. See docs/port/admin-command-bridges.md.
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
  /** A Test Room copy (#644), made by allocating to a Test Player. */
  isTestCopy: boolean;
};

export async function getCardAssignments(
  supabase: SupabaseClient,
  api: ApiFactory = defaultApi(supabase),
): Promise<CardAssignment[]> {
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

/** `instanceId` names one instance, as a test copy needs (#644); without it the card's real
 * instance is unassigned. */
export async function unassignSpellCard(
  supabase: SupabaseClient,
  cardId: string,
  instanceId?: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  try {
    await api().adminUnassignSpellCard(cardId, instanceId);
  } catch (error) {
    throw asRpcError(error);
  }
}
