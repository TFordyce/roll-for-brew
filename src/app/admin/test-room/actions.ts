"use server";

import { revalidatePath } from "next/cache";
import { serverApi } from "@/lib/api/server";
import { optionalString, requireInt, requireString } from "@/lib/formData";
import { runRollPipeline } from "@/app/rounds/roundActionHelpers";

export async function setActingAsAction(formData: FormData): Promise<void> {
  const targetPlayerId = requireString(formData, "targetPlayerId", "setActingAsAction");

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
  const roundId = requireString(formData, "roundId", "submitRollAsAction");
  const playerId = requireString(formData, "playerId", "submitRollAsAction");
  const forcedCardId = optionalString(formData, "forcedCardId");

  const api = await serverApi();
  await runRollPipeline({
    api,
    roundId,
    submit: async () => (await api.submitRollAs(roundId, playerId)).value,
    onCrit: (trigger) => api.drawSpellCardAs(roundId, trigger, playerId, forcedCardId),
  });
}

export async function submitManualRollAsAction(formData: FormData): Promise<void> {
  const roundId = requireString(formData, "roundId", "submitManualRollAsAction");
  const playerId = requireString(formData, "playerId", "submitManualRollAsAction");
  const value = requireInt(formData, "value", "submitManualRollAsAction");
  const forcedCardId = optionalString(formData, "forcedCardId");

  const api = await serverApi();
  await runRollPipeline({
    api,
    roundId,
    submit: async () => {
      await api.submitManualRollAs(roundId, playerId, value);
      return value;
    },
    onCrit: (trigger) => api.drawSpellCardAs(roundId, trigger, playerId, forcedCardId),
  });
}
