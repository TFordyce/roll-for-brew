using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.RoomView;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests.RoomView;

/// <summary>End-to-end projection tests against <see cref="ViewerReadsScenario"/> through
/// <see cref="RoomViewProjector.Project"/>.</summary>
public class ViewerReadsTests(ViewerReadsScenario sc) : IClassFixture<ViewerReadsScenario>
{
    [Fact]
    public async Task Hand_is_held_first_then_pending_swap_with_a_sole_effect_kind()
    {
        var (_, _, v) = await sc.Project(sc.A, sc.R1);
        Assert.Equal(["Greater Detox", "Lesser Detox"], v.Viewer.HeldCards.Select(c => c.CardName));
        Assert.Equal(["held", "pending_swap"], v.Viewer.HeldCards.Select(c => c.Location));
        Assert.All(v.Viewer.HeldCards, c => Assert.Equal("dispel", c.EffectKind));
        Assert.Equal(sc.HeldA, v.Viewer.HeldCards[0].InstanceId);
        Assert.NotNull(v.Viewer.HeldCards[0].Edition);
    }

    [Fact]
    public async Task Pending_draw_is_the_oldest_of_a_resolved_round_with_the_rest_counted()
    {
        var (_, _, v) = await sc.Project(sc.A, sc.R1);
        var draw = v.Viewer.PendingSpellDraw!;
        Assert.Equal((sc.Round0, "nat1", 1), (draw.RoundId, draw.Trigger, draw.OtherCount));
        Assert.Null((await sc.Project(sc.B, sc.R1)).View.Viewer.PendingSpellDraw);
    }

    [Fact]
    public async Task Badges_carry_in_with_the_rounds_each_target_has_left()
    {
        var (_, loaded, v) = await sc.Project(sc.B, sc.R1);
        var live = ActiveEffects.AsOf(loaded.Snapshot, sc.R1, sc.Round2).ToDictionary(e => e.Id, e => e.RoundsRemaining);
        Assert.Equal(4, live.Count);
        Assert.Equal(4, live[sc.EffectMark]);     // after-cast 5, B played r1 since
        Assert.Equal(1, live[sc.EffectCourage]);  // from-cast 3, A played r0 and r1
        Assert.Equal(1, live[sc.EffectKettle]);   // 2 rounds, C played r1 since
        Assert.Null(live[sc.EffectCuppa]);

        // Only polarised effects surface as roster badges.
        var polarisedIds = loaded.Snapshot.SpellCards.Where(c => c.Polarity is not null).Select(c => c.Id).ToHashSet();
        var expectedBadgeIds = ActiveEffects.AsOf(loaded.Snapshot, sc.R1, sc.Round2)
            .Where(e => polarisedIds.Contains(e.CardId)).Select(e => e.Id).ToHashSet();
        var badges = v.Room.Roster.SelectMany(r => r.EffectBadges).ToList();
        Assert.Equal(expectedBadgeIds, badges.Select(b => b.EffectId).ToHashSet());
        Assert.All(badges, b => Assert.Equal(live[b.EffectId], b.RoundsRemaining));
    }

    [Fact]
    public async Task Badges_as_of_yesterdays_last_round_in_the_idle_room()
    {
        var (_, loaded, v) = await sc.Project(sc.B, sc.R0);
        var live = ActiveEffects.AsOf(loaded.Snapshot, sc.R0, sc.Round0).ToDictionary(e => e.Id, e => e.RoundsRemaining);
        Assert.Equal(2, live.Count);
        Assert.Equal(5, live[sc.EffectMark]);
        Assert.Equal(3, live[sc.EffectCourage]);

        var polarisedIds = loaded.Snapshot.SpellCards.Where(c => c.Polarity is not null).Select(c => c.Id).ToHashSet();
        var expectedBadgeIds = ActiveEffects.AsOf(loaded.Snapshot, sc.R0, sc.Round0)
            .Where(e => polarisedIds.Contains(e.CardId)).Select(e => e.Id).ToHashSet();
        Assert.Equal(expectedBadgeIds, v.Room.Roster.SelectMany(r => r.EffectBadges).Select(b => b.EffectId).ToHashSet());
        Assert.Equal(["Lucky Sip"], (await sc.Project(sc.D, sc.R0)).View.Viewer.HeldCards.Select(c => c.CardName));
    }

    [Fact]
    public async Task A_viewer_who_is_not_a_player_in_the_room_is_refused()
    {
        var e = await Assert.ThrowsAsync<CommandRefusal>(() => sc.Project(sc.E, sc.R1));
        Assert.Equal("not_room_member", e.Code);
        // An admin is not a player in a normal room either.
        await Assert.ThrowsAsync<CommandRefusal>(() => sc.Project(sc.F, sc.R1));
    }

    [Fact]
    public async Task An_admin_may_read_the_test_room_and_acting_as_reads_the_puppets_hand()
    {
        await sc.SetActingAs(sc.F, null);
        var (asSelf, _, own) = await sc.Project(sc.F, sc.TestRoom);
        Assert.Equal(sc.F.PlayerId, asSelf);
        Assert.Empty(own.Viewer.HeldCards);

        await sc.SetActingAs(sc.F, sc.A);
        try
        {
            var (asA, _, puppet) = await sc.Project(sc.F, sc.TestRoom);
            Assert.Equal(sc.A.PlayerId, asA);
            Assert.Equal(["Greater Detox", "Lesser Detox"], puppet.Viewer.HeldCards.Select(c => c.CardName));
            // The pending draw is always the real caller's (get_my_pending_spell_draw took no room).
            Assert.Null(puppet.Viewer.PendingSpellDraw);
        }
        finally { await sc.SetActingAs(sc.F, null); }
    }

    [Fact]
    public async Task Pending_dice_are_the_unrolled_dice_cast_on_the_viewer_oldest_first()
    {
        var (_, _, v) = await sc.Project(sc.A, sc.R1);
        Assert.Equal([sc.CastCold, sc.CastSpend], v.Viewer.PendingSpellDice.Select(d => d.CastId));
        Assert.Equal(["Cold Tea", "Liquid Courage"], v.Viewer.PendingSpellDice.Select(d => d.CardName));
        Assert.Equal(["1d4", "1d6"], v.Viewer.PendingSpellDice.Select(d => d.Dice));
    }

    [Fact]
    public async Task Dispel_holder_sees_the_dispellable_tiers_but_never_an_undispellable_effect()
    {
        var (_, _, v) = await sc.Project(sc.A, sc.R1);
        Assert.Equal([sc.EffectMark, sc.EffectCourage, sc.EffectKettle], v.Viewer.DispellableEffects.Select(d => d.EffectId));
        Assert.Equal(sc.B.PlayerId, v.Viewer.DispellableEffects[0].TargetDisplayName);
        Assert.Empty((await sc.Project(sc.B, sc.R1)).View.Viewer.DispellableEffects);
    }

    [Fact]
    public async Task Heist_targets_are_the_other_players_holding_a_card_while_action_window_is_open()
    {
        var (_, loaded, closedView) = await sc.Project(sc.B, sc.R1);
        // Round2 is closed and B is not compelled, so the Action cast window is closed.
        Assert.Empty(closedView.Viewer.HeistTargetIds);

        // When the round is open, Tea Heist reveals the other participants holding a card.
        var openSnapshot = loaded.Snapshot with
        {
            Rounds = [.. loaded.Snapshot.Rounds.Select(r => r.Id == sc.Round2 ? r with { Status = "open", ClosedAt = null } : r)],
        };
        var openView = RoomViewProjector.Project(openSnapshot, loaded.Version, sc.B.PlayerId, loaded.Extras);
        Assert.Equal(new[] { sc.A.PlayerId, sc.C.PlayerId }.Order(StringComparer.Ordinal), openView.Viewer.HeistTargetIds);
        Assert.Empty((await sc.Project(sc.A, sc.R1)).View.Viewer.HeistTargetIds);
    }

    [Fact]
    public async Task Last_drip_passes_over_the_absent_and_the_exempt()
    {
        var drip = (await sc.Project(sc.C, sc.R1)).View.Viewer.LastDripPreview;
        Assert.NotNull(drip);
        Assert.Equal(sc.B.PlayerId, drip.TargetPlayerId);
        Assert.Null(drip.Reason);
        Assert.Equal([new PassedOverRow(sc.D.PlayerId, "absent"), new PassedOverRow(sc.C.PlayerId, "roll_exempt")], drip.PassedOver);
        Assert.Null((await sc.Project(sc.A, sc.R1)).View.Viewer.LastDripPreview);
    }

    [Fact]
    public async Task Pending_casts_compulsions_and_the_revolt_picker()
    {
        var (_, _, c) = await sc.Project(sc.C, sc.R1);
        Assert.Equal([new PendingCastRow(sc.CastYork, "Yorkshire Terror", "OPPONENT")], c.Viewer.PendingCasts);
        Assert.Equal(new CompelledCastRow("A", "Last Drip", sc.B.PlayerId), c.Viewer.CompelledCast!.Mine);
        Assert.Equal([sc.A.PlayerId], c.Viewer.CompelledCast.WaitingOnOthers);
        Assert.Null(c.Viewer.CompelledCast.StepEndedAt);
        Assert.Equal(sc.A.PlayerId, c.Viewer.TeaPartyRevoltPickerId);

        var (_, _, a) = await sc.Project(sc.A, sc.R1);
        Assert.Equal(new CompelledCastRow("A", "Greater Detox", sc.B.PlayerId), a.Viewer.CompelledCast!.Mine);
        Assert.Equal([sc.C.PlayerId], a.Viewer.CompelledCast.WaitingOnOthers);
        Assert.Empty(a.Viewer.PendingCasts);
    }

    [Fact]
    public async Task Reaction_stack_courage_tokens_expected_rollers_and_the_closed_window()
    {
        var (_, loaded, a) = await sc.Project(sc.A, sc.R1);
        Assert.Equal([sc.CastBrewm, sc.CastMilk], a.Viewer.Reaction!.Stack.Select(s => s.CastId));
        Assert.Equal([sc.B.PlayerId, sc.A.PlayerId], a.Viewer.Reaction.Stack.Select(s => s.CasterName));
        Assert.Equal([new CourageTokenRow(sc.EffectCourage, sc.D.PlayerId, sc.D.PlayerId, "1d6")], a.Viewer.Reaction.CourageTokens);
        Assert.Equal(new[] { sc.A.PlayerId, sc.B.PlayerId }.Order(StringComparer.Ordinal),
            LayerReadiness.Of(loaded.Snapshot, sc.Round2, 0).ExpectedRollerIds.Order(StringComparer.Ordinal));
        Assert.NotNull(StallCheck.LayerZeroWindowClosedAt(loaded.Snapshot, sc.Round2));
        Assert.Empty((await sc.Project(sc.B, sc.R1)).View.Viewer.Reaction!.CourageTokens);
    }

    [Fact]
    public async Task An_open_round_reads_no_closed_round_state()
    {
        await sc.SetActingAs(sc.F, sc.A);
        try
        {
            var (_, _, r) = await sc.Project(sc.F, sc.TestRoom);
            Assert.Empty(r.Viewer.PendingCasts);
            Assert.Null(r.Viewer.CompelledCast);
            Assert.Null(r.Viewer.Reaction);
            Assert.Empty(r.Room.ActiveRound!.ExpectedRollerIds);
        }
        finally { await sc.SetActingAs(sc.F, null); }
    }

    [Fact]
    public void Pending_casts_excludes_table_and_all_other_players_placeholders_after_round_close()
    {
        var roomId = Guid.NewGuid();
        var roundId = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);

        SpellCardRow Card(string name, string target, string tier = "rare") =>
            new(Guid.NewGuid(), name, "A", target, tier, "", null, null);
        SpellCardEffectRow Effect(SpellCardRow card, string role, string kind, string ep) =>
            new(Guid.NewGuid(), card.Id, role, kind, JsonDocument.Parse(ep).RootElement, 1);

        var scaldingPour = Card("Scalding Pour", "TABLE");
        var kettleStorm = Card("Kettle Storm", "TABLE", "epic");
        var boilOver = Card("Boil Over", "TABLE");
        var wild = Card("Wild Brew Surge", "WILD", "epic");
        var genie = Card("Genie in the Teapot", "CARD", "epic");
        var yorkshire = Card("Yorkshire Terror", "OPPONENT", "common");
        var brewersBlessing = Card("Brewer's Blessing", "PLAYER", "common");

        SpellCardRow[] cards = [scaldingPour, kettleStorm, boilOver, wild, genie, yorkshire, brewersBlessing];
        SpellCardEffectRow[] effects =
        [
            Effect(scaldingPour, "ALL_OTHER_PLAYERS", "flat_modifier", """{"delta": -3}"""),
            Effect(kettleStorm, "ALL_OTHER_PLAYERS", "flat_modifier", """{"delta": -8}"""),
            Effect(boilOver, "TABLE", "set_modifier", """{"value": 0}"""),
            Effect(wild, "WILD", "wild_dispatch", "{}"),
            Effect(yorkshire, "TARGET", "forced_reroll", "{}"),
            Effect(brewersBlessing, "TARGET", "flat_modifier", """{"delta": 5}"""),
        ];

        string[] playerIds = ["p-a", "p-b", "p-c"];
        var extras = new ViewExtras([.. playerIds.Select(p => new PlayerInfo(p, p, $"{p}@x.test", null, false))],
            null, null, [], null, null);

        RoundSnapshot MakeSnapshot(string status, IReadOnlyList<SpellCastRow> casts, IReadOnlyList<DeckInstanceRow> deck) =>
            new(roomId, now, [new RoomRow(roomId, false)],
                [new RoundRow(roundId, roomId, "p-a", status, now, null, status == "closed" ? now : null, null, null, 0, 0, 0, [], null, null, null)],
                [.. playerIds.Select(p => new RoundParticipantRow(roundId, p, now, null))],
                [], [], casts, [], deck, cards, effects,
                [.. playerIds.Select(p => new RoomPlayerRow(roomId, p, 0))], [], []);

        var open = MakeSnapshot("open", [], []);
        var inDeck = new HashSet<Guid> { scaldingPour.Id };
        long seq = 0;

        (List<SpellCastRow> Casts, DeckInstanceRow Deck) CastPreRoll(SpellCardRow card, CastRequest? req = null, IDieRoller? dice = null)
        {
            var inst = Guid.NewGuid();
            var d = SpellCasting.Cast(open with { InDeckCardIds = [.. inDeck] }, roundId, "p-a", new RollForBrew.Domain.Commands.HeldCard(inst, card.Id), req ?? new CastRequest(), dice ?? new NoDiceRoller());
            var rows = d.Writes.OfType<InsertSpellCast>().Select(w => w.Row with { Seq = ++seq }).ToList();
            return (rows, new DeckInstanceRow(inst, card.Id, "in_deck", null));
        }

        // Pre-roll table-wide placeholder casts (including Wild Brew Surge branch 4 and Genie -> Scalding Pour).
        var placeholderCases = new[]
        {
            CastPreRoll(scaldingPour),
            CastPreRoll(kettleStorm),
            CastPreRoll(boilOver),
            CastPreRoll(wild, dice: new ScriptedDieRoller(4)),
            CastPreRoll(genie, new CastRequest(InvokedCardName: "Scalding Pour")),
        };

        var placeholderCasts = placeholderCases.SelectMany(x => x.Casts).ToList();
        var placeholderDeck = placeholderCases.Select(x => x.Deck).ToList();
        var closedPlaceholdersOnly = MakeSnapshot("closed", placeholderCasts, placeholderDeck);
        var fannedOut = ActiveEffectPersistence.FanOut(closedPlaceholdersOnly, [], roundId, null, new NoDiceRoller())
            .OfType<InsertSpellCast>().Select(w => w.Row with { Seq = ++seq }).ToList();

        var afterClosePlaceholdersOnly = MakeSnapshot("closed", [.. placeholderCasts, .. fannedOut], placeholderDeck);
        Assert.Empty(RoomViewProjector.Project(afterClosePlaceholdersOnly, 1, "p-a", extras).Viewer.PendingCasts);

        // Genuine deferred single-target casts remain visible alongside the ignored placeholders.
        var (oppCasts, oppDeck) = CastPreRoll(yorkshire);
        var (playerCasts, playerDeck) = CastPreRoll(brewersBlessing);
        var (wild6Casts, wild6Deck) = CastPreRoll(wild, dice: new ScriptedDieRoller(6));

        var mixed = MakeSnapshot(
            "closed",
            [.. placeholderCasts, .. fannedOut, .. oppCasts, .. playerCasts, .. wild6Casts],
            [.. placeholderDeck, oppDeck, playerDeck, wild6Deck]);

        var pending = RoomViewProjector.Project(mixed, 1, "p-a", extras).Viewer.PendingCasts;
        Assert.Equal(
        [
            new PendingCastRow(oppCasts[0].Id, "Yorkshire Terror", "OPPONENT"),
            new PendingCastRow(playerCasts[0].Id, "Brewer's Blessing", "PLAYER"),
            new PendingCastRow(wild6Casts[0].Id, "Wild Brew Surge", "WILD"),
        ], pending);
    }
}
