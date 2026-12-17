import type { SupabaseClient } from "@supabase/supabase-js";
import { createClient } from "@/lib/supabase/server";
import { createApiClient, requireApiBaseUrl, type ApiClient } from "./client";

/**
 * Creates an `ApiClient` for server components and server actions, resolving the
 * current Supabase session access token once for the returned client.
 */
export async function serverApi(supabase?: SupabaseClient): Promise<ApiClient> {
  const client = supabase ?? (await createClient());
  const token = (await client.auth.getSession()).data.session?.access_token ?? null;
  return createApiClient(requireApiBaseUrl(), async () => token);
}
