import type { SupabaseClient } from "@supabase/supabase-js";
import { isPortEnabled } from "@/lib/api/portFlags";
import { getActiveRound } from "@/lib/supabase/rounds";
import { autoDeclineStalledRoundReplays } from "@/lib/supabase/roundReplay";
import { enforceStallTimeout } from "@/app/rounds/stallEnforcement";

/** The port flag (migration 0177). On for a room, loading `GET /rooms/{id}/view` enforces its stalls (#561). */
export const STALL_CHECK_FLAG = "stallCheck";

export type RoomStallDeps = {
  isPortEnabled: typeof isPortEnabled;
  autoDeclineStalledRoundReplays: typeof autoDeclineStalledRoundReplays;
  getActiveRound: typeof getActiveRound;
  enforceStallTimeout: typeof enforceStallTimeout;
};

const defaultDeps: RoomStallDeps = { isPortEnabled, autoDeclineStalledRoundReplays, getActiveRound, enforceStallTimeout };

/**
 * The interim stall sweep the client runs before it refetches the view. With `stallCheck` on for
 * the room, the API's view does this itself, so the sweep stands down. It goes with #562, which
 * retires the SQL stall functions.
 */
export async function enforceRoomStall(
  supabase: SupabaseClient,
  roomId: string,
  deps: RoomStallDeps = defaultDeps,
): Promise<void> {
  if (await deps.isPortEnabled(supabase, STALL_CHECK_FLAG, roomId)) return;

  await deps.autoDeclineStalledRoundReplays(supabase);
  const activeRound = await deps.getActiveRound(supabase, roomId);
  if (activeRound) await deps.enforceStallTimeout(supabase, activeRound.id);
}
