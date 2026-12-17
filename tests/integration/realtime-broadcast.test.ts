import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { roomChannelName } from "@/lib/supabase/realtime";
import { createRoomViewStore, type RoomView } from "@/lib/room/roomViewStore";
import { closeTestDb, createTestAdminClient, createTestCleanup, hasAnonTestEnv, signUpAndSignIn } from "./setup";

// #666: realtime broadcast needs nothing in `public`. With PostgREST closed, one signed-in player's room-changed hint
// still reaches another player subscribed to the room's channel. It uses the app's own send and subscribe helpers.
// Room channels are public broadcast channels, so no `realtime.messages` policy is involved. The API's in-transaction
// broadcasts go through `rfb_broadcast` as `rfb_api`, which the C# suite covers (RoomStoreCommandTests).
describe.skipIf(!hasAnonTestEnv)("realtime broadcast with public closed (#666)", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());
  afterAll(() => closeTestDb());

  it("delivers a room-changed hint from one signed-in player to another", async () => {
    const [listener, sender] = await Promise.all([
      signUpAndSignIn(admin, cleanup, "bc-listener"),
      signUpAndSignIn(admin, cleanup, "bc-sender"),
    ]);
    const roomId = crypto.randomUUID();

    let unsubscribe = () => {};
    const received = new Promise<void>((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error("no room-changed broadcast within 10s")), 10_000);
      let readyToReceive = false;
      let onInitialRefetch!: () => void;
      const initialRefetchDone = new Promise<void>((r) => {
        onInitialRefetch = r;
      });
      const store = createRoomViewStore({
        initialView: { version: 0 } as unknown as RoomView,
        fetchView: async () => {
          if (readyToReceive) {
            clearTimeout(timer);
            resolve();
          } else {
            onInitialRefetch();
          }
          return { version: 0 } as unknown as RoomView;
        },
      });
      unsubscribe = store.connectChannel(listener.client, roomId);
      initialRefetchDone
        .then(async () => {
          readyToReceive = true;
          const channel = sender.client.channel(roomChannelName(roomId));
          try {
            const result = await channel.httpSend("room-changed", {});
            if (!result.success) throw new Error(`send failed with status ${result.status}`);
          } finally {
            await sender.client.removeChannel(channel);
          }
        })
        .catch(reject);
    });

    try {
      await expect(received).resolves.toBeUndefined();
    } finally {
      unsubscribe();
    }
  });
});
