import { describe, expect, it, vi } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { enforceRoomStall, STALL_CHECK_FLAG, type RoomStallDeps } from "./roomStall";

const supabase = {} as SupabaseClient;

function deps(flagOn: boolean, activeRound: { id: string } | null = { id: "round-1" }) {
  return {
    isPortEnabled: vi.fn(async () => flagOn),
    autoDeclineStalledRoundReplays: vi.fn(async () => 0),
    getActiveRound: vi.fn(async () => activeRound),
    enforceStallTimeout: vi.fn(async () => ({ action: "none" as const })),
  } as unknown as RoomStallDeps & Record<keyof RoomStallDeps, ReturnType<typeof vi.fn>>;
}

describe("enforceRoomStall", () => {
  it("reads the room's stallCheck flag", async () => {
    const d = deps(false);
    await enforceRoomStall(supabase, "room-a", d);
    expect(d.isPortEnabled).toHaveBeenCalledWith(supabase, STALL_CHECK_FLAG, "room-a");
  });

  it("stands down when the API's view enforces the room's stalls", async () => {
    const d = deps(true);
    await enforceRoomStall(supabase, "room-a", d);
    expect(d.autoDeclineStalledRoundReplays).not.toHaveBeenCalled();
    expect(d.getActiveRound).not.toHaveBeenCalled();
    expect(d.enforceStallTimeout).not.toHaveBeenCalled();
  });

  it("with the flag off, sweeps replays and runs the active round's stall check", async () => {
    const d = deps(false);
    await enforceRoomStall(supabase, "room-a", d);
    expect(d.autoDeclineStalledRoundReplays).toHaveBeenCalledWith(supabase);
    expect(d.enforceStallTimeout).toHaveBeenCalledWith(supabase, "round-1");
  });

  it("with the flag off and no active round, only sweeps replays", async () => {
    const d = deps(false, null);
    await enforceRoomStall(supabase, "room-a", d);
    expect(d.autoDeclineStalledRoundReplays).toHaveBeenCalled();
    expect(d.enforceStallTimeout).not.toHaveBeenCalled();
  });
});
