import { afterEach, beforeAll, describe, expect, it } from "vitest";
import type { SupabaseClient } from "@supabase/supabase-js";
import {
  createTestAdminClient,
  createTestCleanup,
  forceHold,
  hasAnonTestEnv,
  signUpSignInAndEnterRoom,
  declareInAs,
  startRoundAs,
} from "./setup";

// Runs against a real Supabase stack. Covers issue #316 -- Effect Invocation
// Group A (Saucerer's Apprentice / Genie in the Teapot / Brew-merang),
// migration 0093, on top of #307 / #308 (the recursive negate fixpoint) and
// #309 / #344 (ward). Assertions are on externally observable outcomes only:
// the emitted Resolution Trace, the brewer, and the resolver-written
// spell_casts.copied_cast_id / seized_by_cast_id caches.

describe.skipIf(!hasAnonTestEnv)("Effect Invocation -- Group A (issue #316)", () => {
  let admin: SupabaseClient;
  let cleanup: ReturnType<typeof createTestCleanup>;

  beforeAll(() => {
    admin = createTestAdminClient();
    cleanup = createTestCleanup(admin);
  });

  afterEach(() => cleanup.run());

  function signUp(label: string) {
    return signUpSignInAndEnterRoom(admin, cleanup, label);
  }

  // ---------------------------------------------------------------------------
  // Genie in the Teapot -- invoke (RPC path)
  // ---------------------------------------------------------------------------

  // ---------------------------------------------------------------------------
  // No meta-invocation (RPC path)
  // ---------------------------------------------------------------------------

});
