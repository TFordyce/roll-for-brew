using System.Text.Json;
using RollForBrew.Domain.RoomView;
using RollForBrew.Domain.Snapshot;
using static RollForBrew.Tests.RoomView.ViewFixture;

namespace RollForBrew.Tests.RoomView;

public class RoomViewProjectorTests
{
    [Fact]
    public void Idle_room_offers_start_round_and_the_idle_panel_only()
    {
        var v = new ViewFixture().Project();
        Assert.Null(v.Room.ActiveRound);
        Assert.True(v.Viewer.CanStartRound);
        Assert.True(v.Viewer.Panels.IdleRoom);
        Assert.False(v.Viewer.Panels.WhosIn);
        Assert.False(v.Viewer.Panels.RoundReveal);
        Assert.True(v.Viewer.Panels.SpellCards);
        Assert.Null(v.Room.NextStallDeadline);
        Assert.Equal(7, v.Version);
    }

    [Fact]
    public void Names_resolve_for_the_roster_display_name_first_then_email()
    {
        var f = new ViewFixture();
        f.Extras = f.Extras with
        {
            Players = f.Extras.Players.Select(p => p with { DisplayName = p.Id == "bob" ? null : p.DisplayName }).ToList(),
        };
        Assert.Equal(
            new Dictionary<string, string> { ["ann"] = "ANN", ["bob"] = "bob@x.test", ["cat"] = "CAT" },
            f.Project().Room.NamesByPlayerId);
    }

    [Fact]
    public void Roster_is_ordered_by_modifier_and_carries_only_polarised_effect_badges()
    {
        var f = new ViewFixture().OpenRound("ann", "bob", "cat");
        var hex = f.AddCard("Hex", polarity: "negative");
        var silent = f.AddCard("Silent", tier: "rare", polarity: null);
        var c1 = f.AddCast("ann", hex, "flat_modifier", target: "bob");
        var c2 = f.AddCast("ann", silent, "ward", target: "bob");
        f.AddEffect("bob", "ann", hex, c1.Id, "flat_modifier", roundsRemaining: 2);
        f.AddEffect("bob", "ann", silent, c2.Id, "ward", roundsRemaining: 1);

        var v = f.Project();
        Assert.Equal(["ann", "bob", "cat"], v.Room.Roster.Select(r => r.PlayerId));
        Assert.Empty(v.Room.Roster[0].EffectBadges);
        Assert.Equal("Hex", Assert.Single(v.Room.Roster[1].EffectBadges).CardName);
    }

    [Fact]
    public void Roster_entries_flag_who_joined_the_active_round()
    {
        var open = new ViewFixture().OpenRound("ann", "bob").Project();
        Assert.True(open.Room.Roster.Single(r => r.PlayerId == "ann").Joined);
        Assert.True(open.Room.Roster.Single(r => r.PlayerId == "bob").Joined);
        Assert.False(open.Room.Roster.Single(r => r.PlayerId == "cat").Joined);

        Assert.All(new ViewFixture().Project().Room.Roster, r => Assert.False(r.Joined));
    }

    [Fact]
    public void Open_round_the_starter_needs_two_declared_to_close()
    {
        var one = new ViewFixture().OpenRound("ann").Project();
        Assert.True(one.Viewer.IsStarter);
        Assert.False(one.Viewer.CanClose);
        Assert.Equal(1, one.Viewer.NeedMoreToClose);
        Assert.True(one.Viewer.Panels.WhosIn);
        Assert.False(one.Viewer.CanDeclare);
        Assert.False(one.Viewer.CanWithdraw);

        var two = new ViewFixture().OpenRound("ann", "bob").Project();
        Assert.True(two.Viewer.CanClose);
        Assert.Equal(0, two.Viewer.NeedMoreToClose);
    }

    [Fact]
    public void Open_round_a_non_starter_can_declare_then_withdraw()
    {
        var before = new ViewFixture { Viewer = "bob" }.OpenRound("ann").Project();
        Assert.True(before.Viewer.CanDeclare);
        Assert.False(before.Viewer.CanWithdraw);
        Assert.False(before.Viewer.CanClose);

        var after = new ViewFixture { Viewer = "bob" }.OpenRound("ann", "bob").Project();
        Assert.False(after.Viewer.CanDeclare);
        Assert.True(after.Viewer.CanWithdraw);
        Assert.True(after.Viewer.HasDeclared);
    }

    [Fact]
    public void Late_declare_is_offered_to_an_undeclared_viewer_until_any_roll_lands()
    {
        var f = new ViewFixture { Viewer = "cat" }.ClosedRound(0, "ann", "bob");
        Assert.True(f.Project().Viewer.CanDeclareLate);
        Assert.True(f.Project().Viewer.Panels.LateDeclare);

        f.Rolls.Add(Roll("ann", 9));
        Assert.False(f.Project().Viewer.CanDeclareLate);
    }

    [Fact]
    public void Late_declare_is_not_offered_to_someone_already_declared()
    {
        Assert.False(new ViewFixture().ClosedRound(0, "ann", "bob").Project().Viewer.CanDeclareLate);
    }

    [Fact]
    public void Turn_to_roll_needs_expected_roller_and_no_roll_yet()
    {
        var f = new ViewFixture().ClosedRound(0, "ann", "bob");
        var v = f.Project();
        Assert.True(v.Viewer.IsPlayersTurnToRoll);
        Assert.True(v.Viewer.NeedsRollInput);
        Assert.Equal("in_app_only", v.Viewer.RollInputMode);
        Assert.True(v.Viewer.Panels.RollInput);

        f.Extras = f.Extras with { RollInputMode = "both" };
        Assert.Equal("both", f.Project().Viewer.RollInputMode);

        f.Rolls.Add(Roll("ann", 9));
        var rolled = f.Project();
        Assert.False(rolled.Viewer.IsPlayersTurnToRoll);
        Assert.Equal(9, rolled.Viewer.OwnRoll);
        Assert.Null(rolled.Viewer.RollInputMode);
        Assert.False(rolled.Viewer.Panels.RollInput);
    }

    [Fact]
    public void An_exempt_or_excluded_viewer_is_not_expected_to_roll()
    {
        var f = new ViewFixture().ClosedRound(0, "ann", "bob", "cat");
        var loaf = f.AddCard("Loaf of Lipton");
        f.AddCast("ann", loaf, "tea_maker_override", target: "ann", effectParams: """{"exempt_from_rolling": true}""");

        var v = f.Project();
        Assert.False(v.Viewer.IsExpectedToRoll);
        Assert.False(v.Viewer.IsPlayersTurnToRoll);
        Assert.Equal(["bob", "cat"], v.Room.ActiveRound!.ExpectedRollerIds);
    }

    [Fact]
    public void Nobody_rolls_while_the_compelled_cast_step_holds_layer_zero()
    {
        var f = new ViewFixture().ClosedRound(0, "ann", "bob");
        var hex = f.AddCard("Hex");
        var bobsHeld = f.AddHeld("bob", hex);
        var bm = f.AddCard("Brewmageddon");
        f.AddCast("ann", bm, "compel_cast", castInputs: $$"""{"compelled": [{"player_id": "bob", "card_instance_id": "{{bobsHeld.Id}}", "casting_time": "A"}]}""");

        var v = f.Project();
        Assert.False(v.Viewer.IsPlayersTurnToRoll);
        Assert.Empty(v.Room.ActiveRound!.ExpectedRollerIds);
        Assert.True(v.Viewer.Panels.CompelledCast);
        Assert.Equal(["bob"], v.Viewer.CompelledCast!.WaitingOnOthers);
    }

    [Fact]
    public void Expected_roller_ids_are_exposed_on_a_closed_round_in_ordinal_order_and_empty_while_open()
    {
        var open = new ViewFixture().OpenRound("bob", "ann").Project();
        Assert.Empty(open.Room.ActiveRound!.ExpectedRollerIds);

        var closed = new ViewFixture().ClosedRound(0, "cat", "bob").Project();
        Assert.Equal(["bob", "cat"], closed.Room.ActiveRound!.ExpectedRollerIds);
        Assert.False(closed.Viewer.IsExpectedToRoll);
    }

    [Fact]
    public void Compelled_waiting_list_excludes_the_viewer()
    {
        var f = new ViewFixture().ClosedRound(0, "ann", "bob");
        var hex = f.AddCard("Hex");
        var annsHeld = f.AddHeld("ann", hex);
        var bobsHeld = f.AddHeld("bob", hex);
        var bm = f.AddCard("Brewmageddon");
        f.AddCast("bob", bm, "compel_cast", castInputs: $$"""{"compelled": [{"player_id": "ann", "card_instance_id": "{{annsHeld.Id}}", "casting_time": "A"}, {"player_id": "bob", "card_instance_id": "{{bobsHeld.Id}}", "casting_time": "A"}]}""");

        var v = f.Project();
        Assert.Equal(["bob"], v.Viewer.CompelledCast!.WaitingOnOthers);
        Assert.Equal("A", v.Viewer.CompelledCast.Mine!.CastingTime);
    }

    [Fact]
    public void Tie_phase_reads_the_current_layer_roll_and_shows_the_tie_banner_not_the_roll_input_gate()
    {
        var f = new ViewFixture { Viewer = "bob" }.ClosedRound(1, "ann", "bob", "cat");
        f.LayerParticipants.Add(new(RoundId, 1, "ann", T0.AddMinutes(1), null));
        f.LayerParticipants.Add(new(RoundId, 1, "bob", T0.AddMinutes(1), null));
        f.Rolls.Add(Roll("bob", 4, layer: 0));
        var v = f.Project();

        Assert.True(v.Room.ActiveRound!.IsTiePhase);
        Assert.Equal(["ann", "bob"], v.Room.ActiveRound.TiedParticipants.Select(t => t.PlayerId));
        Assert.Equal(["ann", "bob"], v.Room.ActiveRound.ExpectedRollerIds);
        Assert.True(v.Viewer.IsTied);
        Assert.True(v.Viewer.Panels.TieBanner);
        Assert.Null(v.Viewer.OwnRoll);
        Assert.Equal(4, v.Viewer.LayerZeroOwnRoll);
        Assert.True(v.Viewer.IsPlayersTurnToRoll);
        Assert.False(v.Viewer.NeedsRollInput);

        f.Rolls.Add(Roll("bob", 12, layer: 1));
        Assert.Equal(12, f.Project().Viewer.OwnRoll);
    }

    [Fact]
    public void A_viewer_outside_the_tie_sees_no_current_layer_roll()
    {
        var f = new ViewFixture { Viewer = "cat" }.ClosedRound(1, "ann", "bob", "cat");
        f.LayerParticipants.Add(new(RoundId, 1, "ann", T0, null));
        f.Rolls.Add(Roll("cat", 6, layer: 0));
        var v = f.Project();
        Assert.False(v.Viewer.IsTied);
        Assert.Null(v.Viewer.OwnRoll);
        Assert.Equal(6, v.Viewer.LayerZeroOwnRoll);
    }

    [Fact]
    public void Rolled_player_ids_name_who_rolled_the_current_layer_without_values()
    {
        var f = new ViewFixture().ClosedRound(0, "ann", "bob");
        f.Rolls.Add(Roll("bob", 8));
        var a = f.Project().Room.ActiveRound!;
        Assert.Equal(["bob"], a.RolledPlayerIds);
        Assert.True(a.Participants.Single(p => p.PlayerId == "bob").HasRolled);
        Assert.False(a.Participants.Single(p => p.PlayerId == "ann").HasRolled);
    }

    [Fact]
    public void Rolls_from_a_scrapped_generation_do_not_count()
    {
        var f = new ViewFixture().ClosedRound(0, "ann", "bob");
        f.Rounds[0] = Round(RoundId, "closed", closed: T0, generation: 2);
        f.Rolls.Add(Roll("ann", 9, generation: 1));
        Assert.Empty(f.Project().Room.ActiveRound!.RolledPlayerIds);
        Assert.Null(f.Project().Viewer.OwnRoll);
    }

    [Fact]
    public void Participant_rows_carry_the_room_modifier_so_the_client_needs_no_lookup()
    {
        var v = new ViewFixture().OpenRound("ann", "bob", "zed").Project().Room.ActiveRound!;
        Assert.Equal(3, v.Participants.Single(p => p.PlayerId == "ann").Modifier);
        Assert.Equal(2, v.Participants.Single(p => p.PlayerId == "bob").Modifier);
        Assert.Equal(0, v.Participants.Single(p => p.PlayerId == "zed").Modifier);
    }

    [Fact]
    public void The_default_drink_is_this_rounds_order_else_the_most_recent_one()
    {
        var f = new ViewFixture().OpenRound("ann", "bob").WithExtras(e => e with { MyMostRecentOrder = "coffee" });
        Assert.Equal("coffee", f.Project().Viewer.DefaultDrinkType);

        f.Extras = f.Extras with { MyOrderForRound = "tea" };
        Assert.Equal("tea", f.Project().Viewer.DefaultDrinkType);

        Assert.Null(new ViewFixture().OpenRound("ann", "bob").Project().Viewer.DefaultDrinkType);
        Assert.Null(new ViewFixture().WithExtras(e => e with { MyMostRecentOrder = "coffee" }).Project().Viewer.DefaultDrinkType);
    }

    [Fact]
    public void Tea_party_revolt_panel_shows_once_the_dice_are_final_on_any_layer()
    {
        ViewerPart View(int layer, string inputs)
        {
            var f = new ViewFixture().ClosedRound(layer, "ann", "bob");
            f.AddCast("ann", f.AddCard("Tea Party Revolt"), "tea_maker_override", castInputs: inputs, effectParams: """{"mode": "chosen", "picker": "lowest_roller"}""");
            f.Rolls.Add(Roll("ann", 12));
            f.Rolls.Add(Roll("bob", 4));
            return f.Project().Viewer;
        }

        Assert.False(View(0, "{}").Panels.TeaPartyRevolt);
        foreach (var layer in new[] { 0, 1 })
        {
            var v = View(layer, """{"revolt_picker": "bob", "revolt_pick_since": "2026-01-01T09:00:00Z"}""");
            Assert.Equal("bob", v.TeaPartyRevoltPickerId);
            Assert.True(v.Panels.TeaPartyRevolt);
            Assert.False(v.Panels.TieBanner);
        }
    }

    [Fact]
    public void Action_card_pickers_only_show_in_an_open_round_or_for_a_compelled_action()
    {
        ViewFixture Setup(bool closed, bool compelled)
        {
            var prevId = Guid.NewGuid();
            var f = closed ? new ViewFixture().ClosedRound(0, "ann", "bob") : new ViewFixture().OpenRound("ann", "bob");
            f.Rounds.Add(Round(prevId, "resolved", started: T0.AddMinutes(-30), resolved: T0.AddMinutes(-20), brewer: "ann"));

            var detox = f.AddCard("Lesser Detox", soleEffectKind: "dispel", soleEffectParams: """{"tiers": ["common"]}""");
            var heist = f.AddCard("Tea Heist");
            var hex = f.AddCard("Hex");

            var heldDetox = f.AddHeld("ann", detox);
            f.AddHeld("ann", heist);
            f.AddHeld("bob", hex);
            var hexCast = f.AddCast("ann", hex, "flat_modifier", target: "bob");
            f.AddEffect("bob", "ann", hex, hexCast.Id, "flat_modifier");

            if (compelled)
            {
                var bm = f.AddCard("Brewmageddon");
                f.AddCast("bob", bm, "compel_cast", castInputs: $$"""{"compelled": [{"player_id": "ann", "card_instance_id": "{{heldDetox.Id}}", "casting_time": "A"}]}""");
            }
            return f;
        }

        var open = Setup(closed: false, compelled: false).Project().Viewer;
        Assert.Single(open.DispellableEffects);
        Assert.Equal(["bob"], open.HeistTargetIds);

        var closed = Setup(closed: true, compelled: false).Project().Viewer;
        Assert.Empty(closed.DispellableEffects);
        Assert.Empty(closed.HeistTargetIds);

        var compelled = Setup(closed: true, compelled: true).Project().Viewer;
        Assert.Single(compelled.DispellableEffects);
    }

    [Theory]
    [InlineData(null, "no_previous_round")]
    [InlineData("cat", "last_tea_maker_absent")]
    [InlineData("bob", null)]
    public void Last_Drip_in_hand_is_blocked_unless_last_rounds_tea_maker_is_in(string? teaMaker, string? reason)
    {
        var f = new ViewFixture().OpenRound("ann", "bob");
        if (teaMaker is not null)
            f.Rounds.Add(Round(Guid.NewGuid(), "resolved", started: T0.AddMinutes(-30), resolved: T0.AddMinutes(-20), brewer: teaMaker));
        f.AddHeld("ann", f.AddCard("Last Drip", soleEffectKind: "tea_maker_override", soleEffectParams: """{"mode": "prev_round_highest"}"""));
        Assert.Equal(reason, f.Project().Viewer.CastBlockedReason);
    }

    [Theory]
    [InlineData("open", 2, "no_valid_target")]
    [InlineData("open", 3, null)]
    [InlineData("closed", 2, null)]
    public void A_reaction_in_hand_is_only_blocked_while_the_window_is_open(string window, int players, string? reason)
    {
        var f = new ViewFixture().ClosedRound(0, [.. new[] { "ann", "bob", "cat" }.Take(players)]);
        f.Windows.Add(new ReactionWindowRow(Guid.NewGuid(), ViewFixture.RoundId, 0, window, 1, T0, T0));
        f.AddHeld("ann", f.AddCard("Loose Leaf", castingTime: "R", target: "SELF", soleEffectKind: "named_tea_maker_rolloff"));
        Assert.Equal(reason, f.Project().Viewer.CastBlockedReason);
    }

    [Fact]
    public void Heist_targets_need_the_card_in_hand()
    {
        var f = new ViewFixture().OpenRound("ann", "bob");
        var hex = f.AddCard("Hex");
        f.AddHeld("ann", hex);
        f.AddHeld("bob", hex);

        var v = f.Project().Viewer;
        Assert.Empty(v.HeistTargetIds);
    }

    [Fact]
    public void Held_reaction_card_is_the_held_reaction_timed_one()
    {
        var f = new ViewFixture();
        var reaction = f.AddCard("Counter", castingTime: "R");
        var inst = f.AddHeld("ann", reaction);
        var v = f.Project().Viewer;
        Assert.Equal(inst.Id, v.HeldReactionCard!.InstanceId);
    }

    [Fact]
    public void The_held_card_is_the_one_in_hand_whatever_its_timing_and_null_with_an_empty_hand()
    {
        var f = new ViewFixture();
        var drawn = f.AddCard("Just Drawn");
        var action = f.AddCard("Tea Heist");
        f.AddHeld("ann", drawn, location: "pending_swap");
        var heldInst = f.AddHeld("ann", action, location: "held");
        var holding = f.Project().Viewer;
        Assert.Equal(heldInst.Id, holding.HeldCard!.InstanceId);
        Assert.Null(holding.HeldReactionCard);

        Assert.Null(new ViewFixture().Project().Viewer.HeldCard);
    }

    [Fact]
    public void Pending_casts_only_while_closed_and_pending_dice_need_an_active_round()
    {
        ViewFixture Setup(string? status)
        {
            var f = status == "open" ? new ViewFixture().OpenRound("ann", "bob")
                : status == "closed" ? new ViewFixture().ClosedRound(0, "ann", "bob")
                : new ViewFixture();
            var hex = f.AddCard("Hex", target: "OPPONENT");
            var cold = f.AddCard("Cold Tea");
            f.AddCast("ann", hex, "flat_modifier", targetPending: true);
            f.AddCast("bob", cold, "dice_modifier", target: "ann", effectParams: """{"dice": "1d6"}""");
            return f;
        }

        var open = Setup("open").Project().Viewer;
        Assert.Empty(open.PendingCasts);
        Assert.Single(open.PendingSpellDice);
        Assert.True(open.Panels.PendingSpellDie);
        Assert.Equal("in_app_only", open.SpellDieRollInputMode);

        var idle = Setup(null).Project().Viewer;
        Assert.Empty(idle.PendingSpellDice);
        Assert.False(idle.Panels.PendingSpellDie);

        Assert.Single(Setup("closed").Project().Viewer.PendingCasts);
    }

    [Fact]
    public void Spell_draw_choice_lists_the_catalog_names_in_tier_then_name_order()
    {
        var f = new ViewFixture().WithExtras(e => e with { MyPendingSpellDraw = new(Guid.NewGuid(), "nat20", 1) });
        f.AddCard("Zap", target: "SELF", tier: "common");
        f.AddCard("Amp", target: "SELF", tier: "rare");
        f.AddCard("Boo", target: "SELF", tier: "common");
        var d = f.Project().Viewer.PendingSpellDraw!;
        Assert.Equal(["Boo", "Zap", "Amp"], d.CatalogNames);
        Assert.True(f.Project().Viewer.Panels.SpellDrawChoice);
    }

    [Fact]
    public void Reaction_window_exposes_stack_pending_players_and_skip_vote_while_closed()
    {
        var f = new ViewFixture().ClosedRound(0, "ann", "bob");
        var winId = Guid.NewGuid();
        f.Windows.Add(new ReactionWindowRow(winId, RoundId, 0, "open", PollRound: 2, OpenedAt: T0, PollRoundStartedAt: T0));
        var counter = f.AddCard("Counter", castingTime: "R", target: "CARD");
        var annsReaction = f.AddHeld("ann", counter);
        f.AddHeld("bob", counter);
        var bm = f.AddCard("Brewmageddon");
        f.AddCast("bob", bm, "compel_cast", castInputs: $$"""{"compelled": [{"player_id": "ann", "card_instance_id": "{{annsReaction.Id}}", "casting_time": "R"}]}""");
        var courage = f.AddCard("Liquid Courage");
        var courageCast = f.AddCast("bob", courage, "courage_token", target: "ann");
        f.AddEffect("ann", "bob", courage, courageCast.Id, "courage_token", """{"dice": "1d6"}""");
        f.Passes.Add(new ReactionPassRow(winId, 2, "ann"));
        f.SkipVotes.Add(new ReactionSkipVoteRow(winId, 2, "ann"));

        var v = f.Project().Viewer;
        Assert.True(v.Panels.ReactionBanner);
        Assert.Equal(2, v.Reaction!.PollRound);
        Assert.Single(v.Reaction.PendingPlayers);
        Assert.Single(v.Reaction.CourageTokens);
        Assert.True(v.Reaction.Compelled);
    }

    [Fact]
    public void The_reaction_stack_is_also_offered_in_resolution_order_newest_cast_first()
    {
        var f = new ViewFixture().ClosedRound(0, "ann", "bob", "cat");
        var winId = Guid.NewGuid();
        f.Windows.Add(new ReactionWindowRow(winId, RoundId, 0, "open", PollRound: 1, OpenedAt: T0, PollRoundStartedAt: T0));
        var a = f.AddCard("A", castingTime: "R", target: "OPPONENT");
        var b = f.AddCard("B", castingTime: "R", target: "PLAYER");
        var c = f.AddCard("C", castingTime: "R", target: "SELF");
        f.AddCast("ann", a, "flat_modifier", windowId: winId, seq: 1);
        f.AddCast("cat", c, "flat_modifier", windowId: winId, negated: true, seq: 2);
        f.AddCast("bob", b, "flat_modifier", windowId: winId, seq: 3);

        var v = f.Project().Viewer.Reaction!;
        Assert.Equal([3, 2, 1], v.StackInResolutionOrder.Select(s => s.Seq));
        Assert.Equal([1, 2, 3], v.Stack.Select(s => s.Seq));
        Assert.Contains(v.StackInResolutionOrder, s => s.Negated);
    }

    [Fact]
    public void Courage_tokens_only_ride_a_layer_zero_window_and_an_open_round_has_no_window()
    {
        var f = new ViewFixture().ClosedRound(1, "ann", "bob");
        f.LayerParticipants.Add(new(RoundId, 1, "ann", T0, null));
        f.Windows.Add(new ReactionWindowRow(Guid.NewGuid(), RoundId, 1, "open", PollRound: 1, OpenedAt: T0, PollRoundStartedAt: T0));
        var courage = f.AddCard("Liquid Courage");
        var courageCast = f.AddCast("bob", courage, "courage_token", target: "ann");
        f.AddEffect("ann", "bob", courage, courageCast.Id, "courage_token", """{"dice": "1d6"}""");
        Assert.Empty(f.Project().Viewer.Reaction!.CourageTokens);

        var open = new ViewFixture().OpenRound("ann", "bob");
        open.Windows.Add(new ReactionWindowRow(Guid.NewGuid(), RoundId, 0, "open", PollRound: 1, OpenedAt: T0, PollRoundStartedAt: T0));
        Assert.Null(open.Project().Viewer.Reaction);
    }

    [Fact]
    public void Order_round_is_the_active_round_else_the_latest_resolved_one()
    {
        var older = Guid.NewGuid();
        var f = new ViewFixture { Viewer = "ann" };
        f.Rounds.Add(Round(older, "resolved", resolved: T0.AddMinutes(-30), brewer: "bob"));
        f.Rounds.Add(Round(RoundId, "resolved", resolved: T0.AddMinutes(-5), brewer: "cat"));
        f.Participants.Add(Participant("ann", RoundId));
        var v = f.Project().Viewer;
        Assert.Equal(RoundId, v.OrderRoundId);
        Assert.True(v.Panels.Menu);
        Assert.Single(v.MenuParticipants);
        Assert.True(v.OrderCue);

        var open = new ViewFixture().OpenRound("ann", "bob").Project().Viewer;
        Assert.Equal(RoundId, open.OrderRoundId);
        Assert.Null(new ViewFixture().Project().Viewer.OrderRoundId);
        Assert.False(new ViewFixture().Project().Viewer.Panels.Menu);
    }

    [Fact]
    public void Sticky_default_drink_applies_only_when_the_round_has_no_order_yet()
    {
        var none = new ViewFixture().OpenRound("ann", "bob").WithExtras(e => e with { MyMostRecentOrder = "coffee" }).Project().Viewer;
        Assert.Equal("coffee", none.MyMostRecentOrder);
        Assert.Null(none.MyOrderForRound);
        Assert.True(none.OrderCue);

        var placed = new ViewFixture().OpenRound("ann", "bob")
            .WithExtras(e => e with { MyOrderForRound = "tea", MyMostRecentOrder = "coffee" }).Project().Viewer;
        Assert.Equal("tea", placed.MyOrderForRound);
        Assert.Null(placed.MyMostRecentOrder);
        Assert.False(placed.OrderCue);
    }

    [Fact]
    public void Rating_and_replay_panels_follow_their_extras_and_snapshot_pending_replays()
    {
        var f = new ViewFixture().WithExtras(e => e with
        {
            Rateable = new(RoundId, "BOB", "bob@x.test", T0, 4),
        });
        f.PendingReplays.Add(new PendingRoundReplayRow(RoundId, RoomId, "bob", T0));
        var v = f.Project().Viewer;
        Assert.True(v.Panels.BrewRating);
        Assert.Equal(4, v.RateableRound!.MyScore);
        Assert.True(v.Panels.RoundReplayPrompt);
        Assert.False(v.PendingRoundReplay!.IsCaster);
        Assert.Equal("BOB", v.PendingRoundReplay.CasterDisplayName);

        f.Viewer = "bob";
        Assert.True(f.Project().Viewer.PendingRoundReplay!.IsCaster);
    }

    [Fact]
    public void History_lists_resolved_rounds_newest_first_with_the_brewer_name()
    {
        var a = Guid.NewGuid();
        var f = new ViewFixture();
        f.Rounds.Add(Round(a, "resolved", resolved: T0.AddMinutes(-20), brewer: "bob"));
        f.Rounds.Add(Round(RoundId, "resolved", resolved: T0.AddMinutes(-10), brewer: "cat"));
        f.Rounds.Add(Round(Guid.NewGuid(), "cancelled"));

        var h = f.Project().Room.History;
        Assert.Equal([RoundId, a], h.Select(x => x.RoundId));
        Assert.Equal("CAT", h[0].BrewerName);
        Assert.Equal("BOB", h[1].BrewerName);
    }

    [Fact]
    public void The_test_room_has_no_history()
    {
        var f = new ViewFixture { IsTest = true };
        f.Rounds.Add(Round(RoundId, "resolved", resolved: T0, brewer: "bob"));
        Assert.Empty(f.Project().Room.History);
    }

    [Fact]
    public void The_projection_is_computed_for_the_viewer_it_is_given()
    {
        var f = new ViewFixture().ClosedRound(0, "ann", "bob");
        f.Rolls.Add(Roll("ann", 9));
        f.Viewer = "bob";
        var asBob = f.Project();
        Assert.Equal("bob", asBob.Viewer.PlayerId);
        Assert.True(asBob.Viewer.IsPlayersTurnToRoll);
        Assert.Null(asBob.Viewer.OwnRoll);
    }

    [Fact]
    public void Layer_zero_own_discarded_roll_surfaces_for_the_roller_and_stays_null_for_others()
    {
        var f = new ViewFixture().ClosedRound(0, "ann", "bob");
        f.Rolls.Add(Roll("ann", 17, discarded: 4));

        var asAnn = f.Project();
        Assert.Equal(17, asAnn.Viewer.LayerZeroOwnRoll);
        Assert.Equal(4, asAnn.Viewer.LayerZeroOwnDiscardedRoll);

        f.Viewer = "bob";
        var asBob = f.Project();
        Assert.Null(asBob.Viewer.LayerZeroOwnRoll);
        Assert.Null(asBob.Viewer.LayerZeroOwnDiscardedRoll);
    }
}
