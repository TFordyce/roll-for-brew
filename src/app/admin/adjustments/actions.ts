"use server";

import { revalidatePath } from "next/cache";
import { serverApi } from "@/lib/api/server";
import { deleteAdjustmentFailureMessage } from "@/lib/api/refusals";

export type DeleteAdjustmentState = { status: "idle" } | { status: "error"; message: string };

export async function deleteAdjustmentAction(
  _prevState: DeleteAdjustmentState,
  formData: FormData,
): Promise<DeleteAdjustmentState> {
  const adjustmentId = formData.get("adjustmentId");
  const reason = formData.get("reason");

  if (typeof adjustmentId !== "string" || !adjustmentId) {
    throw new Error("deleteAdjustmentAction: missing adjustmentId");
  }
  if (typeof reason !== "string" || !reason.trim()) {
    return { status: "error", message: "A reason is required." };
  }

  const api = await serverApi();
  try {
    await api.adminDeleteModifierAdjustment(adjustmentId, reason);
  } catch (error) {
    const message = deleteAdjustmentFailureMessage(error);
    if (message) return { status: "error", message };
    throw error;
  }

  revalidatePath("/admin/adjustments");
  return { status: "idle" };
}
