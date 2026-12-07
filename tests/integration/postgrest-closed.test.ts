import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  closeTestDb,
  createTestAdminClient,
  createTestAnonClient,
  createTestCleanup,
  hasAnonTestEnv,
  signUpAndSignIn,
} from "./setup";

// #666 (ADR 0013): PostgREST is closed. A signed-in player, and the bare anon key the browser holds, can read, write
// or call nothing in `public`. Every game read and write goes through the C# API instead. The C# guard
// (PublicSchemaClosedTests) pins the grants; this shows the same thing end to end through a real PostgREST.
//
// #667: this is the only file in the suite that calls `/rest/v1`. It passes in two states, and says which it saw:
//   - "closed": the Data API is on and every request is refused with 42501 (permission denied).
//   - "off":    the Data API is switched off, so no request reaches `public` at all. Supabase then answers 404 (no
//               route), 406/PGRST106 (invalid schema) or 503/PGRST002 (no schema cache), depending on the stack.
// Set TEST_DATA_API=on or TEST_DATA_API=off to require one state; unset, either passes but one run can't mix them.

type Refusal = "closed" | "off";
type Response = { data: unknown; error: { code?: string; message?: string } | null; status: number };

const OFF_STATUSES = new Set([404, 406, 503]);
const OFF_CODES = new Set(["PGRST106", "PGRST002", "3F000"]);
const expected = process.env.TEST_DATA_API?.toLowerCase();
const expectedRefusal: Refusal | undefined = expected === "on" ? "closed" : expected === "off" ? "off" : undefined;

function refusalOf({ error, status }: Response): Refusal | "allowed" | "other" {
  if (!error) return "allowed";
  if (error.code === "42501") return "closed";
  if (OFF_STATUSES.has(status) || OFF_CODES.has(error.code ?? "") || /disabled|no route/i.test(error.message ?? "")) {
    return "off";
  }
  return "other";
}

const seen = new Set<Refusal>();

function expectRefused(res: Response, label: string) {
  const refusal = refusalOf(res);
  const why = `${label}: status ${res.status}, code ${res.error?.code}, message ${res.error?.message}`;
  expect(["closed", "off"], why).toContain(refusal);
  expect(res.data, why).toBeNull();
  seen.add(refusal as Refusal);
  if (expectedRefusal) expect(refusal, `${why} (TEST_DATA_API=${expected})`).toBe(expectedRefusal);
  expect([...seen], `${why}: one run saw both 42501 refusals and a switched-off Data API`).toHaveLength(1);
}

// One of each kind of object: a game table, the identity table, the server-only whitelist, a stats view and the
// round menu view.
const RELATIONS = ["rooms", "players", "whitelist", "stats_cups_made_all_time", "round_menu"];

describe.skipIf(!hasAnonTestEnv)("PostgREST is closed to the browser's roles (#666, #667)", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());
  afterAll(async () => {
    console.info(`postgrest-closed: PostgREST was ${[...seen].join(", ") || "not reached"}`);
    await closeTestDb();
  });

  it("refuses a signed-in player and the anon key on every kind of public relation", async () => {
    const { client } = await signUpAndSignIn(admin, cleanup, "closed-read");
    for (const [who, c] of [
      ["authenticated", client],
      ["anon", createTestAnonClient()],
    ] as const) {
      for (const relation of RELATIONS) {
        expectRefused(await c.from(relation).select("*").limit(1), `${who} reading ${relation}`);
      }
    }
  });

  it("refuses a signed-in player's write", async () => {
    const { client, googleSub } = await signUpAndSignIn(admin, cleanup, "closed-write");
    const res = await client
      .from("usual_drinks")
      .insert({ player_id: googleSub, drink_type: "tea", milk: "Dairy", sugar: "None" });
    expectRefused(res, "authenticated writing usual_drinks");
  });

  it("refuses a signed-in player calling the broadcast wrapper or an Auth hook", async () => {
    const { client } = await signUpAndSignIn(admin, cleanup, "closed-rpc");
    const broadcast = await client.rpc("rfb_broadcast", { p_topic: "room:x", p_event: "room-changed", p_payload: {} });
    expectRefused(broadcast, "authenticated calling rfb_broadcast");
    const hook = await client.rpc("check_whitelist_before_user_created", { event: {} });
    expectRefused(hook, "authenticated calling check_whitelist_before_user_created");
  });
});
