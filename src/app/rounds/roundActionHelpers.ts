import { revalidatePath } from "next/cache";
import { ApiError } from "@/lib/api/client";
import { createClient } from "@/lib/supabase/server";
import { drawSpellCardAs, recordPendingSpellDraw } from "@/lib/supabase/spellCards";

export function revalidateRoundSurfaces() {
  revalidatePath("/");
  revalidatePath("/admin/test-room");
}

export async function maybeRecordPendingSpellDraw(
  supabase: Awaited<ReturnType<typeof createClient>>,
  value: number,
  roundId: string,
) {
  if (value === 1) await recordPendingSpellDraw(supabase, roundId, "nat1");
  else if (value === 20) await recordPendingSpellDraw(supabase, roundId, "nat20");
}

export async function maybeDrawSpellCardAs(
  supabase: Awaited<ReturnType<typeof createClient>>,
  value: number,
  roundId: string,
  playerId: string,
  forcedCardId?: string,
) {
  if (value === 1) await drawSpellCardAs(supabase, "nat1", roundId, playerId, forcedCardId);
  else if (value === 20) await drawSpellCardAs(supabase, "nat20", roundId, playerId, forcedCardId);
}

export function isStaleRoundError(error: unknown): boolean {
  const code = (error as { code?: string } | null)?.code;
  return (
    code === "RFB03" ||
    code === "RFB04" ||
    // The API's problem codes for the same races (docs/port/error-codes.md).
    code === "round_not_open_for_rolling" ||
    code === "not_expected_roller" ||
    code === "round_not_open_for_casting" ||
    code === "no_open_reaction_window" ||
    code === "round_not_open_for_declarations" ||
    code === "round_closed_for_late_declare" ||
    code === "round_closed_for_proxy_roll"
  );
}

export type SpellCastActionState = { status: "idle" } | { status: "error"; message: string };

export function spellCastActionError(
  error: unknown,
  fallback = "Something went wrong casting that card — try again.",
): { status: "error"; message: string } {
  // The API's refusal carries SQL's own sentence in `detail`; its `message` is only the status line.
  const message = error instanceof ApiError ? (error.detail ?? error.message) : (error as { message?: string } | null)?.message;
  return {
    status: "error",
    message: message ? message.replace(/^[a-z_]+: /, "") : fallback,
  };
}

export function resolveSpellCastError(error: unknown): SpellCastActionState {
  if (isStaleRoundError(error)) {
    revalidateRoundSurfaces();
    return { status: "idle" };
  }
  return spellCastActionError(error);
}

export type DeclarationActionState = SpellCastActionState;

export function resolveDeclarationError(error: unknown): DeclarationActionState {
  if (isStaleRoundError(error)) {
    revalidateRoundSurfaces();
    return { status: "idle" };
  }
  return spellCastActionError(error, "Something went wrong with that declaration — try again.");
}
