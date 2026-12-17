import { createClient } from "@/lib/supabase/client";
import { apiClientFor, type ApiClient } from "./client";

/** Creates an `ApiClient` backed by the browser Supabase session. */
export function browserApi(): ApiClient {
  return apiClientFor(createClient());
}
