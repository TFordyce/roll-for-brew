using RollForBrew.Api.Problems;
using RollForBrew.Domain.RoomView;

namespace RollForBrew.Tests.RoomView;

/// <summary>#665: the viewer's reads the room view used to get from 15 SQL functions, pinned on
/// <see cref="ViewerReadsScenario"/>. Until the drop, <see cref="ViewerReadsSqlParityTests"/> also
/// checks them against those functions.</summary>
public class ViewerReadsTests(ViewerReadsScenario sc) : IClassFixture<ViewerReadsScenario>
{
    [Fact]
    public async Task Hand_is_held_first_then_pending_swap_with_a_sole_effect_kind()
    {
        var (_, r) = await sc.CSharp(sc.A, sc.R1);
        Assert.Equal(["Greater Detox", "Lesser Detox"], r.HeldCards.Select(c => c.CardName));
        Assert.Equal(["held", "pending_swap"], r.HeldCards.Select(c => c.Location));
        Assert.All(r.HeldCards, c => Assert.Equal("dispel", c.EffectKind));
        Assert.Equal(sc.HeldA, r.HeldCards[0].InstanceId);
        Assert.NotNull(r.HeldCards[0].Edition);
    }

    [Fact]
    public async Task Pending_draw_is_the_oldest_of_a_resolved_round_with_the_rest_counted()
    {
        var (_, r) = await sc.CSharp(sc.A, sc.R1);
        Assert.Equal(new PendingSpellDrawRow(sc.Round0, "nat1", 1), r.PendingSpellDraw);
        Assert.Null((await sc.CSharp(sc.B, sc.R1)).Reads.PendingSpellDraw);
    }

    [Fact]
    public async Task Badges_carry_in_with_the_rounds_each_target_has_left()
    {
        var (_, r) = await sc.CSharp(sc.B, sc.R1);
        var left = r.EffectBadges.ToDictionary(b => b.EffectId, b => b.RoundsRemaining);
        Assert.Equal(4, left.Count);
        Assert.Equal(4, left[sc.EffectMark]);     // after-cast 5, B played r1 since
        Assert.Equal(1, left[sc.EffectCourage]);  // from-cast 3, A played r0 and r1
        Assert.Equal(1, left[sc.EffectKettle]);   // 2 rounds, C played r1 since
        Assert.Null(left[sc.EffectCuppa]);
        Assert.Equal([sc.EffectMark, sc.EffectCourage, sc.EffectKettle, sc.EffectCuppa], r.EffectBadges.Select(b => b.EffectId));
    }

    [Fact]
    public async Task Badges_as_of_yesterdays_last_round_in_the_idle_room()
    {
        var (_, r) = await sc.CSharp(sc.B, sc.R0);
        Assert.Equal([sc.EffectMark, sc.EffectCourage], r.EffectBadges.Select(b => b.EffectId));
        Assert.Equal([5, 3], r.EffectBadges.Select(b => b.RoundsRemaining));
        Assert.Equal(["Lucky Sip"], (await sc.CSharp(sc.D, sc.R0)).Reads.HeldCards.Select(c => c.CardName));
    }

    [Fact]
    public async Task A_viewer_who_is_not_a_player_in_the_room_is_refused()
    {
        var e = await Assert.ThrowsAsync<ProblemException>(() => sc.CSharp(sc.E, sc.R1));
        Assert.Equal("not_room_member", e.Code);
        // An admin is not a player in a normal room either.
        await Assert.ThrowsAsync<ProblemException>(() => sc.CSharp(sc.F, sc.R1));
    }

    [Fact]
    public async Task An_admin_may_read_the_test_room_and_acting_as_reads_the_puppets_hand()
    {
        await sc.SetActingAs(sc.F, null);
        var (asSelf, own) = await sc.CSharp(sc.F, sc.TestRoom);
        Assert.Equal(sc.F.PlayerId, asSelf);
        Assert.Empty(own.HeldCards);

        await sc.SetActingAs(sc.F, sc.A);
        try
        {
            var (asA, puppet) = await sc.CSharp(sc.F, sc.TestRoom);
            Assert.Equal(sc.A.PlayerId, asA);
            Assert.Equal(["Greater Detox", "Lesser Detox"], puppet.HeldCards.Select(c => c.CardName));
            // The pending draw is always the real caller's (get_my_pending_spell_draw took no room).
            Assert.Null(puppet.PendingSpellDraw);
        }
        finally { await sc.SetActingAs(sc.F, null); }
    }

    [Fact]
    public async Task Pending_dice_are_the_unrolled_dice_cast_on_the_viewer_oldest_first()
    {
        var (_, r) = await sc.CSharp(sc.A, sc.R1);
        Assert.Equal([sc.CastCold, sc.CastSpend], r.PendingDice.Select(d => d.CastId));
        Assert.Equal(["Cold Tea", "Liquid Courage"], r.PendingDice.Select(d => d.CardName));
        Assert.Equal(["1d4", "1d6"], r.PendingDice.Select(d => d.Dice));
    }

    [Fact]
    public async Task Dispel_holder_sees_the_dispellable_tiers_but_never_an_undispellable_effect()
    {
        var (_, r) = await sc.CSharp(sc.A, sc.R1);
        Assert.Equal([sc.EffectMark, sc.EffectCourage, sc.EffectKettle], r.Dispellable.Select(d => d.EffectId));
        Assert.Equal(sc.B.PlayerId, r.Dispellable[0].TargetDisplayName);
        Assert.Empty((await sc.CSharp(sc.B, sc.R1)).Reads.Dispellable);
    }

    [Fact]
    public async Task Heist_targets_are_the_other_players_holding_a_card()
    {
        Assert.Equal(new[] { sc.A.PlayerId, sc.C.PlayerId }.Order(StringComparer.Ordinal),
            (await sc.CSharp(sc.B, sc.R1)).Reads.HeistTargetIds);
        Assert.Empty((await sc.CSharp(sc.A, sc.R1)).Reads.HeistTargetIds);
    }

    [Fact]
    public async Task Last_drip_passes_over_the_absent_and_the_exempt()
    {
        var drip = (await sc.CSharp(sc.C, sc.R1)).Reads.LastDripPreview;
        Assert.NotNull(drip);
        Assert.Equal(sc.B.PlayerId, drip.TargetPlayerId);
        Assert.Null(drip.Reason);
        Assert.Equal([new PassedOverRow(sc.D.PlayerId, "absent"), new PassedOverRow(sc.C.PlayerId, "roll_exempt")], drip.PassedOver);
        Assert.Null((await sc.CSharp(sc.A, sc.R1)).Reads.LastDripPreview);
    }

    [Fact]
    public async Task Pending_casts_compulsions_and_the_revolt_picker()
    {
        var (_, c) = await sc.CSharp(sc.C, sc.R1);
        Assert.Equal([new PendingCastRow(sc.CastYork, "Yorkshire Terror", "OPPONENT")], c.PendingCasts);
        Assert.Equal(new CompelledCastRow("A", "Last Drip", sc.B.PlayerId), c.CompelledCast);
        Assert.Equal(new[] { sc.A.PlayerId, sc.C.PlayerId }.Order(StringComparer.Ordinal), c.CompelledStep!.WaitingOn);
        Assert.Null(c.CompelledStep.EndedAt);
        Assert.Equal(sc.A.PlayerId, c.RevoltPickerId);

        var (_, a) = await sc.CSharp(sc.A, sc.R1);
        Assert.Equal(new CompelledCastRow("A", "Greater Detox", sc.B.PlayerId), a.CompelledCast);
        Assert.Empty(a.PendingCasts);
    }

    [Fact]
    public async Task Reaction_stack_courage_tokens_expected_rollers_and_the_closed_window()
    {
        var (_, a) = await sc.CSharp(sc.A, sc.R1);
        Assert.Equal([sc.CastBrewm, sc.CastMilk], a.ReactionStack.Select(s => s.CastId));
        Assert.Equal([sc.B.PlayerId, sc.A.PlayerId], a.ReactionStack.Select(s => s.CasterName));
        Assert.Equal([new CourageTokenRow(sc.EffectCourage, sc.D.PlayerId, sc.D.PlayerId, "1d6")], a.CourageTokens);
        Assert.Equal(new[] { sc.A.PlayerId, sc.B.PlayerId }.Order(StringComparer.Ordinal), a.ExpectedRollerIds.Order(StringComparer.Ordinal));
        Assert.NotNull(a.LayerZeroWindowClosedAt);
        Assert.Empty((await sc.CSharp(sc.B, sc.R1)).Reads.CourageTokens);
    }

    [Fact]
    public async Task An_open_round_reads_no_closed_round_state()
    {
        await sc.SetActingAs(sc.F, sc.A);
        try
        {
            var (_, r) = await sc.CSharp(sc.F, sc.TestRoom);
            Assert.Empty(r.PendingCasts);
            Assert.Null(r.CompelledCast);
            Assert.Null(r.CompelledStep);
            Assert.Empty(r.ReactionStack);
            Assert.Empty(r.ExpectedRollerIds);
            Assert.Null(r.LayerZeroWindowClosedAt);
        }
        finally { await sc.SetActingAs(sc.F, null); }
    }
}
