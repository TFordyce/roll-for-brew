"use server";

import { createClient } from "@/lib/supabase/server";
import { getCurrentPlayer } from "@/lib/supabase/players";
import { enforceRoomStall } from "@/app/rounds/roomStall";

export async function enforceStall(roomId: string): Promise<void> {
  const supabase = await createClient();
  if (!(await getCurrentPlayer(supabase))) return;
  await enforceRoomStall(supabase, roomId);
}
