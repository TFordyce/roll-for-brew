import type { SupabaseClient } from "@supabase/supabase-js";
import { apiClientFor, type ApiClient } from "@/lib/api/client";
import { isPortEnabled, portFlagDecides, portFlagRows } from "@/lib/api/portFlags";

export async function getActingAsPlayerId(
  supabase: SupabaseClient,
  api: () => Pick<ApiClient, "getActingAs"> = () => apiClientFor(supabase),
): Promise<string | null> {
  if (await isPortEnabled(supabase, "getActingAs")) {
    return (await api().getActingAs()).actingAsPlayerId ?? null;
  }
  const { data, error } = await supabase.rpc("get_acting_as");
  if (error) throw error;
  return (data as string | null) ?? null;
}

export async function setActingAs(
  supabase: SupabaseClient,
  targetPlayerId: string,
  api: () => Pick<ApiClient, "setActingAs"> = () => apiClientFor(supabase),
): Promise<void> {
  await api().setActingAs(targetPlayerId);
}

// Slice 8 (#563): End Test Session acts only on the Test Room, so the Test Room's row decides,
// then the global row. The room is looked up only when a room-scoped row exists.
// Flags: docs/port/admin-command-bridges.md.
export async function endTestSession(
  supabase: SupabaseClient,
  api: () => Pick<ApiClient, "endTestSession"> = () => apiClientFor(supabase),
): Promise<void> {
  const rows = await portFlagRows(supabase, "endTestSession");
  let testRoomId: string | undefined;
  if (rows.some((r) => r.room_id !== null)) {
    const { data } = await supabase.from("rooms").select("id").eq("is_test", true).limit(1).maybeSingle();
    testRoomId = (data as { id: string } | null)?.id;
  }
  if (portFlagDecides(rows, testRoomId)) {
    await api().endTestSession();
    return;
  }
  const { error } = await supabase.rpc("end_test_session");
  if (error) throw error;
}
