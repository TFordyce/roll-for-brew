using RollForBrew.Domain;
using RollForBrew.Domain.Commands;

namespace RollForBrew.Tests;

/// <summary>Spec #533, slice 8 (#563): the admin allocation rules at the domain seam, in SQL
/// <c>admin_allocate_spell_card</c>'s check order.</summary>
public class CardAllocationTests
{
    private static readonly Guid Instance = Guid.NewGuid();
    private static readonly Guid MarkCast = Guid.NewGuid();
    private static readonly LiveDrawMark Mark = new("marker", MarkCast);

    private static AllocationFacts Facts(
        bool targetExists = true, Guid? instance = null, string location = "in_deck", string? holder = null,
        LiveDrawMark? mark = null, string? freeSlot = "held", string? targetHeld = null) =>
        new(targetExists, instance ?? Instance, location, holder, mark, freeSlot, targetHeld);

    private static string Refused(AllocationFacts f, string? choice = null) =>
        Assert.Throws<RefusalException>(() => CardAllocation.Decide(f, "target", choice)).Code;

    [Fact]
    public void A_plain_allocation_lands_held_on_the_target_with_no_mark_outcome()
    {
        var plan = CardAllocation.Decide(Facts(), "target", null);
        Assert.Equal(new AllocationPlan(Instance, "target", "held", null, null), plan);
    }

    [Fact]
    public void Refusals_come_in_sql_order()
    {
        Assert.Equal("invalid_mark_choice", Assert.Throws<RefusalException>(() => CardAllocation.Decide(Facts(targetExists: false), "target", "both")).Code);
        Assert.Equal("target_player_not_found", Refused(Facts(targetExists: false, location: "held")));
        Assert.Equal("card_not_found", Refused(Facts() with { InstanceId = null }));
        Assert.Equal("card_already_held", Refused(Facts(location: "held", mark: Mark, targetHeld: "X")));
        Assert.Equal("stale_biscuit_choice_required", Refused(Facts(mark: Mark, targetHeld: "X")));
        Assert.Equal("player_already_holds_card", Refused(Facts(targetHeld: "X")));
    }

    [Fact]
    public void A_card_out_of_the_deck_names_its_holder()
    {
        var e = Assert.Throws<RefusalException>(() => CardAllocation.Decide(Facts(location: "pending_swap", holder: "Alice"), "target", null));
        Assert.Equal("that card is already held by Alice", e.Message);
    }

    [Fact]
    public void A_live_mark_warns_with_the_beneficiary_id_as_the_detail()
    {
        var e = Assert.Throws<RefusalException>(() => CardAllocation.Decide(Facts(mark: Mark), "target", null));
        Assert.Equal("stale_biscuit_choice_required", e.Code);
        Assert.Equal("marker", e.Message);
    }

    [Fact]
    public void Target_allocates_anyway_and_leaves_the_mark_live()
    {
        var plan = CardAllocation.Decide(Facts(mark: Mark), "target", "target");
        Assert.Equal(new AllocationPlan(Instance, "target", "held", null, null), plan);
    }

    [Theory]
    [InlineData("held")]
    [InlineData("pending_swap")]
    public void Beneficiary_lands_in_the_markers_free_slot_and_spends_the_mark(string slot)
    {
        var plan = CardAllocation.Decide(Facts(mark: Mark, freeSlot: slot, targetHeld: "X"), "target", "beneficiary");
        Assert.Equal(new AllocationPlan(Instance, "marker", slot, "redirected", MarkCast), plan);
    }

    [Fact]
    public void Beneficiary_with_a_full_hand_fizzles_to_the_target_and_spends_the_mark()
    {
        var plan = CardAllocation.Decide(Facts(mark: Mark, freeSlot: null), "target", "beneficiary");
        Assert.Equal(new AllocationPlan(Instance, "target", "held", "fizzled", MarkCast), plan);
    }

    [Fact]
    public void A_fizzle_onto_a_target_holding_a_card_is_refused()
    {
        Assert.Equal("player_already_holds_card", Refused(Facts(mark: Mark, freeSlot: null, targetHeld: "X"), "beneficiary"));
    }

    // ---- Test copies (#644)

    [Theory]
    [InlineData("held")]
    [InlineData("pending_swap")]
    [InlineData("in_deck")]
    public void A_test_player_always_gets_a_copy_wherever_the_real_instance_is(string location)
    {
        var plan = CardAllocation.Decide(Facts(location: location, holder: "Craig") with { TargetIsTest = true }, "target", null);
        Assert.Equal(new AllocationPlan(Instance, "target", "held", null, null, TestCopy: true), plan);
    }

    [Fact]
    public void A_test_player_holding_a_card_is_still_RFB08()
    {
        Assert.Equal("player_already_holds_card", Refused(Facts(location: "held", targetHeld: "X") with { TargetIsTest = true }));
    }

    [Fact]
    public void Stale_Biscuit_rules_run_unchanged_for_a_copy()
    {
        var f = Facts(location: "held", mark: Mark) with { TargetIsTest = true, BeneficiaryIsTest = true };
        Assert.Equal("stale_biscuit_choice_required", Refused(f));
        Assert.Equal(new AllocationPlan(Instance, "marker", "held", "redirected", MarkCast, TestCopy: true),
            CardAllocation.Decide(f, "target", "beneficiary"));
        Assert.Equal(new AllocationPlan(Instance, "target", "held", "fizzled", MarkCast, TestCopy: true),
            CardAllocation.Decide(f with { BeneficiaryFreeSlot = null }, "target", "beneficiary"));
        Assert.Equal("stale_biscuit_mark_gone", Refused(Facts(location: "held") with { TargetIsTest = true }, "beneficiary"));
    }

    [Fact]
    public void A_copy_never_lands_with_a_real_beneficiary()
    {
        var f = Facts(mark: Mark) with { TargetIsTest = true, BeneficiaryIsTest = false };
        // The real instance is in the deck: the real marker gets it, as SQL would do.
        Assert.Equal(new AllocationPlan(Instance, "marker", "held", "redirected", MarkCast), CardAllocation.Decide(f, "target", "beneficiary"));
        // The real instance is held: no copy can go to a real player, so RFB07 as before.
        Assert.Equal("card_already_held", Refused(f with { Location = "held" }, "beneficiary"));
    }

    [Fact]
    public void Beneficiary_without_a_live_mark_is_refused()
    {
        Assert.Equal("stale_biscuit_mark_gone", Refused(Facts(), "beneficiary"));
    }
}
