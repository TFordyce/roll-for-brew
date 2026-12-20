"use server";

import { revalidatePath } from "next/cache";
import { serverApi } from "@/lib/api/server";
import { deleteRoundFailureMessage } from "@/lib/api/refusals";

export type DeleteRoundState = { status: "idle" } | { status: "error"; message: string };

export async function deleteRoundAction(
  _prevState: DeleteRoundState,
  formData: FormData,
): Promise<DeleteRoundState> {
  const roundId = formData.get("roundId");
  const reason = formData.get("reason");

  if (typeof roundId !== "string" || !roundId) {
    throw new Error("deleteRoundAction: missing roundId");
  }
  if (typeof reason !== "string" || !reason.trim()) {
    return { status: "error", message: "A reason is required." };
  }

  const api = await serverApi();
  try {
    await api.adminDeleteRound(roundId, reason);
  } catch (error) {
    const message = deleteRoundFailureMessage(error);
    if (message) return { status: "error", message };
    throw error;
  }

  revalidatePath("/admin/rounds");
  return { status: "idle" };
}
