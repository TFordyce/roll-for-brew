namespace RollForBrew.Domain.Commands;

/// <summary>The target's oldest live Stale Biscuit (<c>next_draw</c> Draw Redirect) mark, as
/// <c>_lock_next_draw_mark</c> returns it: the marker who benefits and the mark's cast row.</summary>
public sealed record LiveDrawMark(string BeneficiaryId, Guid SourceCastId);

/// <summary>What an admin allocation reads before it decides. <paramref name="InstanceId"/> is
/// null for an unknown card. <paramref name="CurrentHolderName"/> is the holder's display name
/// (or email, or id) when the card is out of the deck. <paramref name="BeneficiaryFreeSlot"/> is
/// <c>_rr_free_hand_slot</c> of the mark's beneficiary: held, pending_swap, or null for a full hand.
/// <paramref name="TargetHeldCardName"/> names the card the target holds or is mid-swap on.</summary>
public sealed record AllocationFacts(
    bool TargetExists,
    Guid? InstanceId,
    string? Location,
    string? CurrentHolderName,
    LiveDrawMark? Mark,
    string? BeneficiaryFreeSlot,
    string? TargetHeldCardName);

/// <summary>Where the card lands. <paramref name="SpendMark"/> is the mark's cast row to stamp
/// spent with <paramref name="Outcome"/> (redirected or fizzled), or null when no mark ran.</summary>
public sealed record AllocationPlan(Guid InstanceId, string Recipient, string Slot, string? Outcome, Guid? SpendMark);

/// <summary>Admin spell card allocation (#154, #471): SQL <c>admin_allocate_spell_card</c>'s rules
/// over facts the caller has already read. Checks run in SQL's order, so the first refusal is the
/// one SQL would raise. An allocation is not a draw: a live Stale Biscuit mark on the target warns
/// (RFB57) until the admin picks 'target' (the mark stays live) or 'beneficiary' (the card lands
/// where the mark sends it and the mark is spent; a full hand fizzles to the target).</summary>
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
        if (f.Location != "in_deck")
            throw new CommandRefusal("card_already_held", $"that card is already held by {f.CurrentHolderName}");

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

        if (recipient == targetId && f.TargetHeldCardName is { } held)
            throw new CommandRefusal("player_already_holds_card", $"that player already holds {held}");

        return new AllocationPlan(instance, recipient, slot, outcome, outcome is null ? null : f.Mark!.SourceCastId);
    }
}
