import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import { createTestAdminClient, createTestAnonClient, createTestCleanup, hasAnonTestEnv, signUpAndSignIn } from "./setup";

// #666 (ADR 0013): PostgREST is closed. A signed-in player, and the bare anon key the browser holds, can read, write
// or call nothing in `public`. Every game read and write goes through the C# API instead. The C# guard
// (PublicSchemaClosedTests) pins the grants; this shows the same thing end to end through a real PostgREST.

// One of each kind of object: a game table, the identity table, the server-only whitelist, a stats view and the
// round menu view.
const RELATIONS = ["rooms", "players", "whitelist", "stats_cups_made_all_time", "round_menu"];

describe.skipIf(!hasAnonTestEnv)("PostgREST is closed to the browser's roles (#666)", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());

  it("refuses a signed-in player and the anon key on every kind of public relation", async () => {
    const { client } = await signUpAndSignIn(admin, cleanup, "closed-read");
    for (const [who, c] of [
      ["authenticated", client],
      ["anon", createTestAnonClient()],
    ] as const) {
      for (const relation of RELATIONS) {
        const { data, error } = await c.from(relation).select("*").limit(1);
        expect(error?.code, `${who} reading ${relation}`).toBe("42501");
        expect(data, `${who} reading ${relation}`).toBeNull();
      }
    }
  });

  it("refuses a signed-in player's write", async () => {
    const { client, googleSub } = await signUpAndSignIn(admin, cleanup, "closed-write");
    const { error } = await client
      .from("usual_drinks")
      .insert({ player_id: googleSub, drink_type: "tea", milk: "Dairy", sugar: "None" });
    expect(error?.code).toBe("42501");
  });

  it("refuses a signed-in player calling the broadcast wrapper or an Auth hook", async () => {
    const { client } = await signUpAndSignIn(admin, cleanup, "closed-rpc");
    const broadcast = await client.rpc("rfb_broadcast", { p_topic: "room:x", p_event: "room-changed", p_payload: {} });
    expect(broadcast.error).not.toBeNull();
    const hook = await client.rpc("check_whitelist_before_user_created", { event: {} });
    expect(hook.error).not.toBeNull();
  });
});
