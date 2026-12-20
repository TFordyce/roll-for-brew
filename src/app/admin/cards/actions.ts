"use server";

import { revalidatePath } from "next/cache";
import { serverApi } from "@/lib/api/server";
import { allocateCardFailure } from "@/lib/api/refusals";
import type { MarkChoice } from "@/lib/api/types";

export type AllocateSpellCardState =
  | { status: "idle" }
  | { status: "error"; message: string }
  | { status: "mark_warning"; playerId: string; beneficiaryId: string; message: string }
  | { status: "notice"; message: string };

export async function allocateSpellCardAction(
  _prevState: AllocateSpellCardState,
  formData: FormData,
): Promise<AllocateSpellCardState> {
  const cardId = formData.get("cardId");
  const playerId = formData.get("playerId");

  if (typeof cardId !== "string" || !cardId) {
    throw new Error("allocateSpellCardAction: missing cardId");
  }
  if (typeof playerId !== "string" || !playerId) {
    return { status: "error", message: "Pick a player first." };
  }

  const markChoiceField = formData.get("markChoice");
  if (markChoiceField === "cancel") {
    return { status: "idle" };
  }
  const markChoice: MarkChoice | null =
    markChoiceField === "target" || markChoiceField === "beneficiary" ? markChoiceField : null;

  const api = await serverApi();
  let result;
  try {
    result = await api.adminAllocateSpellCard(cardId, playerId, markChoice);
  } catch (error) {
    const failure = allocateCardFailure(error);
    if (failure?.kind === "error") {
      return { status: "error", message: failure.message };
    }
    if (failure?.kind === "mark_warning") {
      return {
        status: "mark_warning",
        playerId,
        beneficiaryId: failure.beneficiaryId,
        message: failure.message,
      };
    }
    throw error;
  }

  revalidatePath("/admin/cards");
  if (result.isTestCopy) {
    return {
      status: "notice",
      message:
        result.drawRedirectOutcome === "fizzled"
          ? "Test copy created: the marker's hand was full, so the Stale Biscuit fizzled and the target got the copy."
          : "Test copy created for the Test Player. The real card was not touched.",
    };
  }
  if (result.drawRedirectOutcome === "fizzled") {
    return {
      status: "notice",
      message: "The marker's hand was full, so the Stale Biscuit fizzled: the card went to the target and the mark is spent.",
    };
  }
  return { status: "idle" };
}

export async function unassignSpellCardAction(formData: FormData): Promise<void> {
  const cardId = formData.get("cardId");
  if (typeof cardId !== "string" || !cardId) {
    throw new Error("unassignSpellCardAction: missing cardId");
  }

  const instanceId = formData.get("instanceId");
  const api = await serverApi();
  await api.adminUnassignSpellCard(cardId, typeof instanceId === "string" && instanceId ? instanceId : undefined);
  revalidatePath("/admin/cards");
}
