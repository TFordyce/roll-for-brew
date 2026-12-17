import { revalidatePath } from "next/cache";
import { ApiError, type ApiClient } from "@/lib/api/client";
import { isStaleRoundError } from "@/lib/api/refusals";

export { isStaleRoundError };

export function revalidateRoundSurfaces() {
  revalidatePath("/");
  revalidatePath("/admin/test-room");
}

export async function maybeRecordPendingSpellDraw(
  api: Pick<ApiClient, "recordPendingSpellDraw">,
  value: number,
  roundId: string,
) {
  if (value === 1) await api.recordPendingSpellDraw(roundId, "nat1");
  else if (value === 20) await api.recordPendingSpellDraw(roundId, "nat20");
}

export async function maybeDrawSpellCardAs(
  api: Pick<ApiClient, "drawSpellCardAs">,
  value: number,
  roundId: string,
  playerId: string,
  forcedCardId?: string,
) {
  if (value === 1) await api.drawSpellCardAs(roundId, "nat1", playerId, forcedCardId);
  else if (value === 20) await api.drawSpellCardAs(roundId, "nat20", playerId, forcedCardId);
}

export type SpellCastActionState = { status: "idle" } | { status: "error"; message: string };

export function spellCastActionError(
  error: unknown,
  fallback = "Something went wrong casting that card — try again.",
): { status: "error"; message: string } {
  // The API's refusal carries its sentence in `detail`; `message` is only the status line.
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
