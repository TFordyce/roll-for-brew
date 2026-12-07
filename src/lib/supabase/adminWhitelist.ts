import type { SupabaseClient } from "@supabase/supabase-js";
import { ApiError, apiClientFor, type ApiClient } from "@/lib/api/client";

// #679: the whitelist, managed from /admin/whitelist through the C# API. It replaces the
// whitelist:add script, which wrote to /rest/v1 with the service-role key. The API trims,
// lowercases, validates and dedupes; this only splits what the admin pasted.
type ApiFactory = () => ApiClient;
const defaultApi = (supabase: SupabaseClient): ApiFactory => () => apiClientFor(supabase);

export type WhitelistEntry = { email: string; createdAt: string };

export type AddToWhitelistResult = { added: string[]; alreadyWhitelisted: string[] };

/** Splits a pasted list on commas, semicolons and whitespace (newlines included). */
export function splitEmails(raw: string): string[] {
  return raw.split(/[\s,;]+/).filter((e) => e.length > 0);
}

export async function listWhitelist(
  supabase: SupabaseClient,
  api: ApiFactory = defaultApi(supabase),
): Promise<WhitelistEntry[]> {
  return (await api().adminListWhitelist()).map((row) => ({ email: row.email, createdAt: row.createdAt }));
}

export async function addToWhitelist(
  supabase: SupabaseClient,
  emails: string[],
  api: ApiFactory = defaultApi(supabase),
): Promise<AddToWhitelistResult> {
  const res = await api().adminAddToWhitelist(emails);
  return { added: res.added, alreadyWhitelisted: res.alreadyWhitelisted };
}

export async function removeFromWhitelist(
  supabase: SupabaseClient,
  email: string,
  api: ApiFactory = defaultApi(supabase),
): Promise<void> {
  await api().adminRemoveFromWhitelist(email);
}

const MESSAGES: Record<string, string> = {
  admin_required: "Only an admin can change the whitelist.",
  whitelist_emails_required: "Enter at least one email.",
  whitelist_too_many_emails: "That's too many emails at once (100 at most).",
  whitelist_email_not_found: "That email is no longer on the whitelist.",
};

/** What to show for an API refusal, or null for anything else (which the caller rethrows). An invalid
 * email shows the API's detail, which names the emails. */
export function whitelistFailureMessage(error: unknown): string | null {
  if (!(error instanceof ApiError) || !error.code) return null;
  if (error.code === "whitelist_email_invalid") {
    const detail = error.detail ?? "";
    return detail ? detail.charAt(0).toUpperCase() + detail.slice(1) + "." : "Not a valid email.";
  }
  return MESSAGES[error.code] ?? null;
}
