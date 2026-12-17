import { describe, expect, it } from "vitest";
import { ApiError } from "./client";
import {
  allocateCardFailure,
  backfillFailureMessage,
  deleteAdjustmentFailureMessage,
  deleteRoundFailureMessage,
  isCardNotInDeckError,
  isOrderWindowClosedError,
  isRoundAlreadyActiveError,
  isSkipVoteRefusedError,
  isStaleRoundError,
  logAdjustmentFailureMessage,
  whitelistFailureMessage,
} from "./refusals";
import { splitEmails } from "./types";

describe("whitelistFailureMessage & splitEmails", () => {
  it("splits a pasted list on commas, semicolons and whitespace", () => {
    expect(splitEmails(" a@x.test,b@x.test;\n c@x.test\t\n")).toEqual(["a@x.test", "b@x.test", "c@x.test"]);
    expect(splitEmails(" , \n")).toEqual([]);
  });

  it("turns API refusals into messages and leaves anything else to the caller", () => {
    expect(whitelistFailureMessage(new ApiError("/x", 400, "whitelist_email_invalid", "not a valid email: nope"))).toBe(
      "Not a valid email: nope.",
    );
    expect(whitelistFailureMessage(new ApiError("/x", 403, "admin_required", "caller is not an admin"))).toBe(
      "Only an admin can change the whitelist.",
    );
    expect(whitelistFailureMessage(new ApiError("/x", 404, "whitelist_email_not_found"))).toBe(
      "That email is no longer on the whitelist.",
    );
    expect(whitelistFailureMessage(new ApiError("/x", 500, "internal_error"))).toBeNull();
    expect(whitelistFailureMessage(new Error("boom"))).toBeNull();
  });
});

describe("backfillFailureMessage", () => {
  it("strips the admin_backfill_round: prefix and formats a known refusal detail into a sentence", () => {
    expect(
      backfillFailureMessage(
        new ApiError(
          "/rounds/backfill",
          400,
          "backfill_layer_still_tied",
          "admin_backfill_round: layer 0 is still tied — a further layer is required",
        ),
      ),
    ).toBe("Layer 0 is still tied — a further layer is required.");
  });

  it("falls back when a known refusal has no detail", () => {
    expect(backfillFailureMessage(new ApiError("/rounds/backfill", 400, "backfill_no_layers", ""))).toBe(
      "Could not backfill that round.",
    );
  });

  it.each([
    [new ApiError("/rounds/backfill", 422, "backfill_not_resolvable", "brewer is not a participant")],
    [new Error("network")],
    [null],
  ])("leaves unknown errors to throw", (error) => {
    expect(backfillFailureMessage(error)).toBeNull();
  });
});

describe("admin delete & adjustment refusal mappers", () => {
  it("maps admin round deletion refusals", () => {
    expect(deleteRoundFailureMessage(new ApiError("/x", 403, "admin_required_delete_round", "caller is not an admin"))).toBe(
      "Caller is not an admin.",
    );
    expect(deleteRoundFailureMessage(new ApiError("/x", 404, "round_not_found"))).toBe("Could not delete that round.");
    expect(deleteRoundFailureMessage(new ApiError("/x", 500, "internal_error"))).toBeNull();
  });

  it("maps admin adjustment deletion refusals with fallbacks", () => {
    expect(deleteAdjustmentFailureMessage(new ApiError("/x", 403, "admin_required_delete_adjustment"))).toBe(
      "Only an admin can delete an adjustment.",
    );
    expect(deleteAdjustmentFailureMessage(new ApiError("/x", 400, "delete_adjustment_reason_required"))).toBe(
      "A reason is required.",
    );
    expect(deleteAdjustmentFailureMessage(new ApiError("/x", 404, "adjustment_not_found"))).toBe("Adjustment not found.");
    expect(deleteAdjustmentFailureMessage(new ApiError("/x", 500, "internal_error"))).toBeNull();
  });

  it("maps settings adjustment logging refusals", () => {
    expect(logAdjustmentFailureMessage(new ApiError("/x", 400, "adjustment_delta_zero"))).toBe("Enter a non-zero whole number.");
    expect(logAdjustmentFailureMessage(new ApiError("/x", 400, "adjustment_reason_required"))).toBe("A reason is required.");
    expect(logAdjustmentFailureMessage(new ApiError("/x", 409, "adjustment_target_not_in_room"))).toBe(
      "That player isn't in today's room.",
    );
    expect(logAdjustmentFailureMessage(new ApiError("/x", 500, "internal_error"))).toBeNull();
  });

  it("maps card allocation conflicts and Stale Biscuit warnings", () => {
    expect(allocateCardFailure(new ApiError("/x", 409, "stale_biscuit_choice_required", "p-marker"))).toEqual({
      kind: "mark_warning",
      beneficiaryId: "p-marker",
      message: "That player has a live Stale Biscuit mark.",
    });
    expect(allocateCardFailure(new ApiError("/x", 409, "card_already_held", "that card is already held by Pat"))).toEqual({
      kind: "error",
      message: "That card is already held by Pat.",
    });
    expect(allocateCardFailure(new ApiError("/x", 403, "admin_required", "caller is not an admin"))).toBeNull();
  });
});

describe("round & order refusal predicates", () => {
  it.each([
    "round_not_open_for_rolling",
    "not_expected_roller",
    "round_not_open_for_casting",
    "no_open_reaction_window",
    "round_not_open_for_declarations",
    "round_closed_for_late_declare",
    "round_closed_for_proxy_roll",
  ])("isStaleRoundError treats %s as a lost race", (code) => {
    expect(isStaleRoundError(new ApiError("/x", 409, code))).toBe(true);
  });

  it("isStaleRoundError does not swallow caller errors or legacy RFB codes", () => {
    expect(isStaleRoundError(new ApiError("/x", 403, "admin_required"))).toBe(false);
    expect(isStaleRoundError({ code: "RFB03" })).toBe(false);
  });

  it("matches order, card, skip-vote, and round-active problem codes", () => {
    expect(isOrderWindowClosedError(new ApiError("/x", 409, "order_round_not_open"))).toBe(true);
    expect(isOrderWindowClosedError(new ApiError("/x", 409, "order_window_closed"))).toBe(true);
    expect(isOrderWindowClosedError(new ApiError("/x", 400, "order_drink_type_invalid"))).toBe(false);
    expect(isCardNotInDeckError(new ApiError("/x", 409, "card_not_in_deck"))).toBe(true);
    expect(isSkipVoteRefusedError(new ApiError("/x", 409, "skip_vote_too_early"))).toBe(true);
    expect(isSkipVoteRefusedError(new ApiError("/x", 409, "skip_vote_not_allowed"))).toBe(true);
    expect(isRoundAlreadyActiveError(new ApiError("/x", 409, "round_already_active"))).toBe(true);
  });
});
