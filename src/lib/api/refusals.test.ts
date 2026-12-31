import { describe, expect, it, vi } from "vitest";
import { ApiError } from "./client";
import {
  castBlockedMessage,
  allocateCardFailure,
  backfillFailureMessage,
  DEFAULT_DECLARATION_ERROR,
  DEFAULT_SPELL_CAST_ERROR,
  declarationActionError,
  declarationFailureMessage,
  deleteAdjustmentFailureMessage,
  deleteRoundFailureMessage,
  isCardNotInDeckError,
  isOrderWindowClosedError,
  isRoundAlreadyActiveError,
  isSkipVoteRefusedError,
  isStaleRoundError,
  logAdjustmentFailureMessage,
  resolveDeclarationError,
  resolveSpellCastError,
  spellCastActionError,
  spellCastFailureMessage,
  whitelistFailureMessage,
} from "./refusals";
import { splitEmails } from "./params";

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
    "no_pending_swap_decision",
    "no_pending_spell_draw",
    "replay_decision_state",
    "no_pending_spell_die",
    "cast_not_awaiting_target",
    "no_revolt_pick_outstanding",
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

describe("castBlockedMessage", () => {
  it("says why the held card can't be played, or nothing when it can", () => {
    expect(castBlockedMessage(null)).toBeNull();
    expect(castBlockedMessage("last_tea_maker_absent")).toContain("isn't in this round");
    expect(castBlockedMessage("no_previous_round")).toContain("no earlier round today");
    expect(castBlockedMessage("no_valid_target")).toContain("nobody this card can be used on");
    expect(castBlockedMessage("something_new")).toBe("You can't play this card right now.");
  });
});

describe("declaration & spell cast refusal formatting", () => {
  it("maps declaration refusal codes to user-facing sentences regardless of raw API detail", () => {
    expect(
      declarationFailureMessage(
        new ApiError("/rounds/r1/declaration", 403, "not_present_in_room", "caller is not present in this round's room"),
      ),
    ).toBe("You are not present in this round's room.");
    expect(
      declarationFailureMessage(
        new ApiError("/rounds/r1/declaration", 422, "starter_cannot_withdraw", "the round starter cannot withdraw their own declaration"),
      ),
    ).toBe("The round starter cannot withdraw their own declaration.");
  });

  it("maps fixed spell cast refusal codes cleanly by code", () => {
    expect(
      spellCastFailureMessage(new ApiError("/rounds/r1/casts", 409, "no_held_card", "cast_spell_card: caller is not holding a card")),
    ).toBe("You are not holding a card.");
    expect(
      spellCastFailureMessage(new ApiError("/rounds/r1/casts", 422, "heist_target_empty_hand")),
    ).toBe("That player is not holding a card to steal.");
  });

  it("formats detail-bearing spell refusal codes and strips known command prefixes", () => {
    expect(
      spellCastFailureMessage(
        new ApiError(
          "/rounds/r1/casts/c1/die",
          400,
          "die_value_out_of_range",
          "resolve_pending_spell_die_manual: value must be between 1 and 6",
        ),
      ),
    ).toBe("Value must be between 1 and 6.");
    expect(
      spellCastFailureMessage(
        new ApiError(
          "/rounds/r1/casts",
          422,
          "invalid_cast_target",
          "cast_spell_card: Stir the Pot requires exactly two chosen players",
        ),
      ),
    ).toBe("Stir the Pot requires exactly two chosen players.");
    expect(
      spellCastFailureMessage(new ApiError("/rounds/r1/casts/c1/die", 400, "die_value_out_of_range", "")),
    ).toBe("That total is not possible on these dice.");
  });

  it("uses user-facing fallbacks instead of leaking raw ApiError status lines", () => {
    expect(spellCastActionError(new ApiError("/rounds/r1/casts", 500, "internal_error"))).toEqual({
      status: "error",
      message: DEFAULT_SPELL_CAST_ERROR,
    });
    expect(declarationActionError(new ApiError("/rounds/r1/declaration", 500, "internal_error"))).toEqual({
      status: "error",
      message: DEFAULT_DECLARATION_ERROR,
    });
    expect(spellCastActionError(null)).toEqual({
      status: "error",
      message: DEFAULT_SPELL_CAST_ERROR,
    });
    expect(declarationActionError(new Error("boom"))).toEqual({
      status: "error",
      message: "boom",
    });
  });

  it("resolveSpellCastError and resolveDeclarationError treat stale-round races as quiet refreshes", () => {
    const onStale = vi.fn();
    expect(resolveSpellCastError(new ApiError("/x", 409, "no_open_reaction_window"), onStale)).toEqual({ status: "idle" });
    expect(onStale).toHaveBeenCalledTimes(1);

    onStale.mockReset();
    expect(resolveDeclarationError(new ApiError("/x", 409, "round_closed_for_late_declare"), onStale)).toEqual({ status: "idle" });
    expect(onStale).toHaveBeenCalledTimes(1);

    onStale.mockReset();
    expect(resolveSpellCastError(new ApiError("/x", 422, "not_an_action_card"), onStale)).toEqual({
      status: "error",
      message: "Only Action cards can be cast pre-roll.",
    });
    expect(onStale).not.toHaveBeenCalled();
  });
});
