"use server";

import { revalidatePath } from "next/cache";
import { serverApi } from "@/lib/api/server";
import { isStaleRoundError } from "@/lib/api/refusals";
import { maybeDrawSpellCardAs, revalidateRoundSurfaces } from "@/app/rounds/roundActionHelpers";
import { advanceRound } from "@/app/rounds/advanceRound";

export async function setActingAsAction(formData: FormData): Promise<void> {
  const targetPlayerId = formData.get("targetPlayerId");
  if (typeof targetPlayerId !== "string" || !targetPlayerId) {
    throw new Error("setActingAsAction: missing targetPlayerId");
  }

  const api = await serverApi();
  await api.setActingAs(targetPlayerId);
  revalidatePath("/admin/test-room");
}

export async function endTestSessionAction(): Promise<void> {
  const api = await serverApi();
  await api.endTestSession();
  revalidatePath("/admin/test-room");
}

export async function submitRollAsAction(formData: FormData): Promise<void> {
  const roundId = formData.get("roundId");
  const playerId = formData.get("playerId");
  const rawForcedCardId = formData.get("forcedCardId");
  const forcedCardId = typeof rawForcedCardId === "string" && rawForcedCardId ? rawForcedCardId : undefined;
  if (typeof roundId !== "string" || !roundId) {
    throw new Error("submitRollAsAction: missing roundId");
  }
  if (typeof playerId !== "string" || !playerId) {
    throw new Error("submitRollAsAction: missing playerId");
  }

  const api = await serverApi();
  let value: number;
  try {
    ({ value } = await api.submitRollAs(roundId, playerId));
  } catch (error) {
    if (!isStaleRoundError(error)) throw error;
    revalidateRoundSurfaces();
    return;
  }
  await maybeDrawSpellCardAs(api, value, roundId, playerId, forcedCardId);
  await advanceRound(api, roundId, "layerRolled");

  revalidateRoundSurfaces();
}

export async function submitManualRollAsAction(formData: FormData): Promise<void> {
  const roundId = formData.get("roundId");
  const playerId = formData.get("playerId");
  const rawValue = formData.get("value");
  const value = typeof rawValue === "string" ? Number(rawValue) : NaN;
  const rawForcedCardId = formData.get("forcedCardId");
  const forcedCardId = typeof rawForcedCardId === "string" && rawForcedCardId ? rawForcedCardId : undefined;

  if (typeof roundId !== "string" || !roundId) {
    throw new Error("submitManualRollAsAction: missing roundId");
  }
  if (typeof playerId !== "string" || !playerId) {
    throw new Error("submitManualRollAsAction: missing playerId");
  }
  if (!Number.isInteger(value)) {
    throw new Error("submitManualRollAsAction: value must be a whole number");
  }

  const api = await serverApi();
  try {
    await api.submitManualRollAs(roundId, playerId, value);
  } catch (error) {
    if (!isStaleRoundError(error)) throw error;
    revalidateRoundSurfaces();
    return;
  }
  await maybeDrawSpellCardAs(api, value, roundId, playerId, forcedCardId);
  await advanceRound(api, roundId, "layerRolled");

  revalidateRoundSurfaces();
}
