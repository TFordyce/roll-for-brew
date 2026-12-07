"use server";

import { revalidatePath } from "next/cache";
import { createClient } from "@/lib/supabase/server";
import {
  addToWhitelist,
  removeFromWhitelist,
  splitEmails,
  whitelistFailureMessage,
} from "@/lib/supabase/adminWhitelist";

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

  const supabase = await createClient();
  try {
    const result = await addToWhitelist(supabase, emails);
    revalidatePath("/admin/whitelist");
    return { status: "success", ...result };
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

  const supabase = await createClient();
  try {
    await removeFromWhitelist(supabase, email);
  } catch (error) {
    const message = whitelistFailureMessage(error);
    if (message) return { status: "error", message };
    throw error;
  }
  revalidatePath("/admin/whitelist");
  return { status: "idle" };
}
