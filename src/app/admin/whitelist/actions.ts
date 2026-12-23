"use server";

import { revalidatePath } from "next/cache";
import { serverApi } from "@/lib/api/server";
import { whitelistFailureMessage } from "@/lib/api/refusals";
import { splitEmails } from "@/lib/api/params";

export type AddToWhitelistState =
  | { status: "idle" }
  | { status: "error"; message: string }
  | { status: "success"; added: string[]; alreadyWhitelisted: string[] };

export async function addToWhitelistAction(
  _prevState: AddToWhitelistState,
  formData: FormData,
): Promise<AddToWhitelistState> {
  const raw = formData.get("emails");
  if (typeof raw !== "string") {
    throw new Error("addToWhitelistAction: missing emails");
  }
  const emails = splitEmails(raw);
  if (emails.length === 0) {
    return { status: "error", message: "Enter at least one email." };
  }

  const api = await serverApi();
  try {
    const result = await api.adminAddToWhitelist(emails);
    revalidatePath("/admin/whitelist");
    return { status: "success", added: result.added, alreadyWhitelisted: result.alreadyWhitelisted };
  } catch (error) {
    const message = whitelistFailureMessage(error);
    if (message) return { status: "error", message };
    throw error;
  }
}

export type RemoveFromWhitelistState = { status: "idle" } | { status: "error"; message: string };

export async function removeFromWhitelistAction(
  _prevState: RemoveFromWhitelistState,
  formData: FormData,
): Promise<RemoveFromWhitelistState> {
  const email = formData.get("email");
  if (typeof email !== "string" || !email) {
    throw new Error("removeFromWhitelistAction: missing email");
  }

  const api = await serverApi();
  try {
    await api.adminRemoveFromWhitelist(email);
  } catch (error) {
    const message = whitelistFailureMessage(error);
    if (message) return { status: "error", message };
    throw error;
  }
  revalidatePath("/admin/whitelist");
  return { status: "idle" };
}
