import { describe, it, expect } from "vitest";
import * as fc from "fast-check";
import { ApiError } from "./client";
import { backfillFailureMessage, isStaleRoundError } from "./refusals";

describe("API refusals bug-fix property tests", () => {
  // e6259ac0d: backfillFailureMessage strips admin_backfill_round: prefix.
  it("Prop e6259ac0d: backfillFailureMessage always strips admin_backfill_round prefix", () => {
    const knownCodes = [
      "backfill_layer_roster_mismatch",
      "backfill_roll_out_of_range",
      "backfill_extra_layer",
      "backfill_layer_still_tied",
    ];
    fc.assert(
      fc.property(
        fc.constantFrom(...knownCodes),
        fc.string({ minLength: 1, maxLength: 40 }).filter((s) => !s.includes("admin_backfill_round")),
        (code, detailBody) => {
          const err = new ApiError("/rounds/backfill", 422, code, `admin_backfill_round: ${detailBody}`, "Backfill failed");
          const msg = backfillFailureMessage(err);
          expect(msg).not.toBeNull();
          expect(msg!).not.toContain("admin_backfill_round:");
        },
      ),
    );
  });

  // 9b159a18d: isStaleRoundError classifies strictly by ApiError.code, independent of message wording.
  it("Prop 9b159a18d: isStaleRoundError classifies by error code regardless of message text", () => {
    const staleCodes = [
      "round_not_open_for_rolling",
      "not_expected_roller",
      "round_not_open_for_casting",
      "no_open_reaction_window",
      "round_not_open_for_declarations",
    ];
    fc.assert(
      fc.property(
        fc.constantFrom(...staleCodes),
        fc.string(),
        fc.string(),
        (code, title, detail) => {
          const err = new ApiError("/rounds/1/rolls", 409, code, detail, title);
          expect(isStaleRoundError(err)).toBe(true);

          const nonStale = new ApiError("/rounds/1/rolls", 409, "some_other_code", detail, title);
          expect(isStaleRoundError(nonStale)).toBe(false);
        },
      ),
    );
  });
});
