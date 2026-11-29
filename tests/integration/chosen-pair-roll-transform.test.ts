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

// Runs against a real Supabase stack. Covers issue #318 -- Tier A primitive 2,
// the chosen-pair roll transform (migration 0096): swap / set-both-lower /
// set-both-higher over a caster-named pair, generalising roll_swap past the
// automatic highest<->lowest pick. Cards: Brew-tal Swap (Reaction, swap),
// Stir the Pot (Action, swap two OTHER players), Steaming Mug Bond (Action,
// min), Tea for Two (Action, max). Assertions are on externally observable
// outcomes only: the mutated rolls, the recorded cast_inputs.roll_transform,
// the emitted Resolution Trace, and the picked brewer.

describe.skipIf(!hasAnonTestEnv)("chosen-pair roll transform (#318)", () => {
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
  type Player = Awaited<ReturnType<typeof signUp>>;

  async function startRound(starter: Player, others: Player[]) {
    const { data: roundId, error } = await startRoundAs(starter.client);
    expect(error).toBeNull();
    cleanup.trackRound(roundId as string);
    for (const o of others) {
      const { error: dErr } = await declareInAs(o.client, roundId);
      expect(dErr).toBeNull();
    }
    return roundId as string;
  }

  // ----------------------------------------------------------------------
  // The by-name cast branches: Brew-tal Swap (Reaction)
  // ----------------------------------------------------------------------

  // ----------------------------------------------------------------------
  // The by-name cast branches: Stir the Pot / Steaming Mug Bond / Tea for Two
  // ----------------------------------------------------------------------
});
