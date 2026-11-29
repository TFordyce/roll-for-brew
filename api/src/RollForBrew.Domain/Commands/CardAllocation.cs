namespace RollForBrew.Domain.Commands;

/// <summary>The target's oldest live Stale Biscuit (<c>next_draw</c> Draw Redirect) mark, as
/// <c>_lock_next_draw_mark</c> returns it: the marker who benefits and the mark's cast row.</summary>
public sealed record LiveDrawMark(string BeneficiaryId, Guid SourceCastId);

/// <summary>What an admin allocation reads before it decides. <paramref name="InstanceId"/> is
/// null for an unknown card. <paramref name="CurrentHolderName"/> is the holder's display name
/// (or email, or id) when the card is out of the deck. <paramref name="BeneficiaryFreeSlot"/> is
/// <c>_rr_free_hand_slot</c> of the mark's beneficiary: held, pending_swap, or null for a full hand.
/// <paramref name="TargetHeldCardName"/> names the card the target holds or is mid-swap on.
/// <paramref name="TargetIsTest"/> and <paramref name="BeneficiaryIsTest"/> are <c>players.is_test</c>
/// (#644): a Test Player gets a test copy rather than the real instance.</summary>
public sealed record AllocationFacts(
    bool TargetExists,
    Guid? InstanceId,
    string? Location,
    string? CurrentHolderName,
    LiveDrawMark? Mark,
    string? BeneficiaryFreeSlot,
    string? TargetHeldCardName,
    bool TargetIsTest = false,
    bool BeneficiaryIsTest = false);

/// <summary>Where the card lands. <paramref name="SpendMark"/> is the mark's cast row to stamp
/// spent with <paramref name="Outcome"/> (redirected or fizzled), or null when no mark ran. With
/// <paramref name="TestCopy"/> the card lands as a new test copy of <paramref name="InstanceId"/>'s
/// card, and the real instance is left alone (#644).</summary>
public sealed record AllocationPlan(Guid InstanceId, string Recipient, string Slot, string? Outcome, Guid? SpendMark, bool TestCopy = false);

/// <summary>Admin spell card allocation (#154, #471): SQL <c>admin_allocate_spell_card</c>'s rules
/// over facts the caller has already read. Checks run in SQL's order, so the first refusal is the
/// one SQL would raise. An allocation is not a draw: a live Stale Biscuit mark on the target warns
/// (RFB57) until the admin picks 'target' (the mark stays live) or 'beneficiary' (the card lands
/// where the mark sends it and the mark is spent; a full hand fizzles to the target).
///
/// Test copies (#644): a card landing with a Test Player is always a new test copy, whether or not
/// the real instance is in the deck. That keeps Test Room play out of the real deck: a real card a
/// puppet held would be missing from real draws. So RFB07 does not apply to a Test Player, and the
/// Stale Biscuit rules run unchanged. A copy only ever lands with a Test Player: if the mark sends
/// the card to a real beneficiary, the real instance is used and RFB07 applies as before.</summary>
public static class CardAllocation
{
    public static void RequireMarkChoice(string? markChoice)
    {
        if (markChoice is not (null or "target" or "beneficiary"))
            throw new CommandRefusal("invalid_mark_choice", $"unknown mark choice {markChoice}");
    }

    public static AllocationPlan Decide(AllocationFacts f, string targetId, string? markChoice)
    {
        RequireMarkChoice(markChoice);
        if (!f.TargetExists) throw new CommandRefusal("target_player_not_found", "target player does not exist");
        if (f.InstanceId is not { } instance) throw new CommandRefusal("card_not_found", "unknown card");
        if (f.Location != "in_deck" && !f.TargetIsTest)
            throw CardAlreadyHeld(f);

        // SQL raises RFB57 with the beneficiary's name in the message and their id in the detail;
        // the API's problem detail carries the id, which is what the admin page needs.
        if (f.Mark is { } live && markChoice is null)
            throw new CommandRefusal("stale_biscuit_choice_required", live.BeneficiaryId);

        var recipient = targetId;
        var slot = "held";
        string? outcome = null;
        if (markChoice == "beneficiary")
        {
            if (f.Mark is not { } mark)
                throw new CommandRefusal("stale_biscuit_mark_gone", "that player no longer has a live Stale Biscuit mark");
            if (f.BeneficiaryFreeSlot is { } free)
            {
                outcome = "redirected";
                slot = free;
                recipient = mark.BeneficiaryId;
            }
            else outcome = "fizzled";
        }

        var testCopy = recipient == targetId ? f.TargetIsTest : f.BeneficiaryIsTest;
        if (!testCopy && f.Location != "in_deck") throw CardAlreadyHeld(f);

        if (recipient == targetId && f.TargetHeldCardName is { } held)
            throw new CommandRefusal("player_already_holds_card", $"that player already holds {held}");

        return new AllocationPlan(instance, recipient, slot, outcome, outcome is null ? null : f.Mark!.SourceCastId, testCopy);
    }

    private static CommandRefusal CardAlreadyHeld(AllocationFacts f) =>
        new("card_already_held", $"that card is already held by {f.CurrentHolderName}");
}
