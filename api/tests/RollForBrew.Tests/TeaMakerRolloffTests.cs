using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Recap;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.RoomView;
using RollForBrew.Domain.Snapshot;
using static RollForBrew.Tests.RolloffRound;

namespace RollForBrew.Tests;

/// <summary>Tea-Maker Roll-offs (#709): Topsy-Tea and Drip Tray with players tied for their pick.</summary>
public class TeaMakerRolloffTests
{
    private const string Topsy = "Topsy-Tea", Drip = "Drip Tray";

    private static readonly SpellCardRow[] Cards =
        [.. new[] { Topsy, Drip, "Dunkin Disaster", "Loose Leaf", "The Last Cuppa", "Earl of Earl Grey", "Cloud of Cream", "Mug Mirror" }
            .Select(name => new SpellCardRow(Guid.NewGuid(), name, "A", "TABLE", "rare", "", null, null))];

    private static readonly DeckInstanceRow[] Instances = [.. Cards.Select(c => new DeckInstanceRow(Guid.NewGuid(), c.Id, "in_deck", null))];

    private static SpellCastRow Cast(string card, string? kind, string effect, long seq, string caster = "p-a", string? target = null, string inputs = "{}") => new(
        Guid.NewGuid(), Round, caster, Instances[Array.FindIndex(Cards, c => c.Name == card)].Id, target, false, kind, Json(effect), null,
        Now.AddMinutes(-1).AddSeconds(seq), Window, false, seq, "TABLE", Json(inputs), null, null, null, 0, null);

    private static SpellCastRow Override(string card, long seq = 1) => Cast(card, "tea_maker_override",
        card == Topsy ? """{"mode": "highest_roll"}""" : """{"mode": "highest_modifier", "no_modifier_gain": true}""", seq);

    private static RoundSnapshot Snapshot(int[] rolls, int[]? modifiers = null, params SpellCastRow[] casts) =>
        Closed(rolls, modifiers, casts, Instances, Cards);

    private static RoundSnapshot WithEffect(RoundSnapshot s, string card, string kind, string player, string effect = "{}")
    {
        var cast = Cast(card, kind, effect, 0, player, player) with { ReactionWindowId = null };
        return s with
        {
            SpellCasts = [cast, .. s.SpellCasts],
            ActiveEffects = [.. s.ActiveEffects, new ActiveEffectRow(Guid.NewGuid(), Room, player, player, cast.Id,
                Cards.Single(c => c.Name == card).Id, kind, Json(effect), null, Now, false, null)],
        };
    }

    private static int? Gain(Decision<AdvanceOutcome> d) => Assert.Single(d.Writes.OfType<SetRoundResolution>()).BrewerModifierGain;

    [Theory]
    [InlineData(8, 14, "p-b")]
    [InlineData(14, 8, "p-c")]
    public void Players_tied_for_highest_roll_under_Topsy_Tea_roll_off_and_the_lowest_brews(int b, int c, string brewer)
    {
        var (s, d) = Advance(Snapshot([3, 17, 17], null, Override(Topsy)));
        AssertRollsOff(d, 1, "p-b", "p-c");

        (_, d) = Roll(s, ("p-b", b), ("p-c", c));

        Assert.Equal("brewer", d.Result.Outcome);
        Assert.Equal(brewer, d.Result.BrewerId);
        Assert.Equal(0, d.Result.Layer);
        Assert.Equal(3, Gain(d));
    }

    [Theory]
    [InlineData(8, 14, "p-b")]
    [InlineData(14, 8, "p-c")]
    public void Players_tied_for_highest_modifier_under_Drip_Tray_roll_off_and_the_brewer_gains_no_modifier(int b, int c, string brewer)
    {
        var (s, d) = Advance(Snapshot([3, 9, 17], [1, 5, 5], Override(Drip)));
        AssertRollsOff(d, 1, "p-b", "p-c");

        (_, d) = Roll(s, ("p-b", b), ("p-c", c));

        Assert.Equal(brewer, d.Result.BrewerId);
        Assert.Equal(0, Gain(d));
        Assert.DoesNotContain(d.Writes, w => w is IncrementRoomPlayerModifier);
    }

    [Fact]
    public void Tied_totals_roll_off_and_the_roll_off_compares_the_bare_dice()
    {
        var (s, d) = Advance(Snapshot([3, 8, 18], [0, 10, 0], Override(Topsy)));
        AssertRollsOff(d, 1, "p-b", "p-c");

        (_, d) = Roll(s, ("p-b", 5), ("p-c", 6));

        Assert.Equal("p-b", d.Result.BrewerId);
    }

    [Theory]
    [InlineData(new[] { 4, 15, 14 }, new[] { 0, 0, 5 }, "p-c")]
    [InlineData(new[] { 3, 17, 17 }, new[] { 0, 2, 0 }, "p-b")]
    [InlineData(new[] { 3, 20, 17 }, new[] { 0, 0, 5 }, "p-b")] // A nat 20 beats 17 +5.
    [InlineData(new[] { 1, 9, 8 }, new[] { 15, 0, 0 }, "p-b")] // A nat 1 loses to 9 +0.
    public void Topsy_Tea_picks_the_highest_total_unless_a_natural_decides_it(int[] rolls, int[] modifiers, string brewer)
    {
        var (_, d) = Advance(Snapshot(rolls, modifiers, Override(Topsy)));

        Assert.Equal(brewer, d.Result.BrewerId);
        Assert.DoesNotContain(d.Writes, w => w is AdvanceTieLayer);
    }

    [Theory]
    [InlineData(new[] { 20, 20, 17 }, new[] { "p-a", "p-b" })]
    [InlineData(new[] { 1, 1, 1 }, new[] { "p-a", "p-b", "p-c" })]
    public void Matching_naturals_roll_off_whatever_their_modifiers(int[] rolls, string[] tied)
    {
        var (_, d) = Advance(Snapshot(rolls, [0, 3, 5], Override(Topsy)));

        AssertRollsOff(d, 1, tied);
    }

    [Fact]
    public void Only_the_players_tied_on_the_lowest_roll_roll_again()
    {
        var (s, _) = Advance(Snapshot([17, 17, 17, 2], null, Override(Topsy)));
        (s, var d) = Roll(s, ("p-a", 5), ("p-b", 12), ("p-c", 5));
        AssertRollsOff(d, 2, "p-a", "p-c");
        Assert.Equal([1, 2], TeaMakerRolloffs.Of(s, Round).Select(r => r.Layer));
        (_, d) = Roll(s, ("p-a", 9), ("p-c", 4));

        Assert.Equal("p-c", d.Result.BrewerId);
    }

    [Theory]
    [InlineData(Topsy, "p-b")]
    [InlineData(Drip, "p-c")]
    public void With_no_tie_the_card_picks_at_once(string card, string brewer)
    {
        var (s, d) = Advance(Snapshot([3, 17, 9], [0, 2, 5], Override(card)));

        Assert.Equal(brewer, d.Result.BrewerId);
        Assert.Empty(TeaMakerRolloffs.Of(s, Round));
    }

    [Fact]
    public void Only_the_last_override_cast_can_cause_a_roll_off()
    {
        // Topsy-Tea is tied, but Drip Tray was cast after it and isn't.
        var (_, d) = Advance(Snapshot([3, 17, 17], [0, 2, 5], Override(Topsy, 1), Override(Drip, 2)));

        Assert.Equal("p-c", d.Result.BrewerId);
    }

    [Fact]
    public void A_countered_override_causes_no_roll_off()
    {
        var (_, d) = Advance(Snapshot([3, 17, 17], null, Override(Topsy) with { Negated = true }));

        Assert.Equal("p-a", d.Result.BrewerId);
    }

    [Fact]
    public void A_Cloud_of_Cream_holder_never_joins_a_Drip_Tray_roll_off()
    {
        var s = WithEffect(Snapshot([3, 9, 17, 12], [1, 5, 5, 5], Override(Drip)), "Cloud of Cream", "targeting_skip", "p-b");

        AssertRollsOff(Advance(s).Decision, 1, "p-c", "p-d");
    }

    [Fact]
    public void An_immune_player_never_joins_the_roll_off()
    {
        var s = WithEffect(Snapshot([3, 17, 17, 17], null, Override(Topsy)), "The Last Cuppa", "brewer_immunity", "p-b", """{"override_proof": true}""");

        AssertRollsOff(Advance(s).Decision, 1, "p-c", "p-d");
    }

    [Fact]
    public void An_immune_player_leaves_a_two_way_tie_to_the_other_and_the_recap_says_why()
    {
        var s = WithEffect(Snapshot([3, 17, 17], null, Override(Topsy)), "The Last Cuppa", "brewer_immunity", "p-b", """{"override_proof": true}""");
        var (_, d) = Advance(s);

        Assert.Equal("p-c", d.Result.BrewerId);
        Assert.Contains("\"immunity_tier\": \"tea_maker_override\"", Assert.Single(d.Writes.OfType<SetRoundTraceAndSummary>()).TraceJson);
    }

    [Fact]
    public void The_Earl_can_be_rolled_off_and_passes_the_title_on_only_when_they_lose()
    {
        var s = WithEffect(Snapshot([3, 17, 17], null, Override(Topsy)), "Earl of Earl Grey", "brewer_immunity", "p-b", """{"mode": "earl"}""");
        (s, var d) = Advance(s);
        AssertRollsOff(d, 1, "p-b", "p-c");

        var loses = Roll(s, ("p-b", 2), ("p-c", 9)).Decision;
        Assert.Equal("p-b", loses.Result.BrewerId);
        Assert.Equal("p-a", Assert.Single(loses.Writes.OfType<TransferEarlTitle>()).ToPlayerId);

        var wins = Roll(s, ("p-b", 9), ("p-c", 2)).Decision;
        Assert.Equal("p-c", wins.Result.BrewerId);
        Assert.DoesNotContain(wins.Writes, w => w is TransferEarlTitle);
    }

    [Fact]
    public void Loose_Leaf_still_works_for_whoever_the_roll_off_names()
    {
        var s = Snapshot([3, 17, 17], null, Override(Topsy), Cast("Loose Leaf", "named_tea_maker_rolloff", "{}", 2, "p-b", "p-b"));
        (s, _) = Advance(s);
        (s, var d) = Roll(s, ("p-b", 2), ("p-c", 9));

        // p-b is named, so they roll off against the second-lowest of the first rolls.
        Assert.Equal("tie", d.Result.Outcome);
        Assert.Equal(2, d.Result.Layer);
        Assert.Contains("p-b", d.Result.TiedPlayerIds!);
        Assert.False(CardRolloffs.IsAt(s, Round, 2));
    }

    [Fact]
    public void Loose_Leaf_rolls_off_against_the_second_lowest_total_on_bare_dice()
    {
        var (s, d) = Advance(Snapshot([4, 9, 11], [0, 6, 0], Cast("Loose Leaf", "named_tea_maker_rolloff", "{}", 1, "p-a", "p-a")));
        Assert.Equal(["p-a", "p-c"], d.Result.TiedPlayerIds);

        (_, d) = Roll(s, ("p-a", 12), ("p-c", 7));

        Assert.Equal("p-c", d.Result.BrewerId);
    }

    [Fact]
    public void A_swap_roll_off_then_a_tea_maker_roll_off_swaps_the_dice_only_once()
    {
        var s = Snapshot([3, 17, 17, 17], null, Cast("Dunkin Disaster", "roll_swap", "{}", 1), Override(Topsy, 2));
        (s, var d) = Advance(s);
        AssertRollsOff(d, 1, "p-b", "p-c", "p-d");

        // p-b takes the 3 and p-a the 17, so Topsy-Tea is tied between the other three.
        (s, d) = Roll(s, ("p-b", 2), ("p-c", 9), ("p-d", 12));
        Assert.Equal(2, d.Result.Layer);
        Assert.Equal(["p-a", "p-c", "p-d"], d.Result.TiedPlayerIds);

        (s, d) = Roll(s, ("p-a", 11), ("p-c", 4), ("p-d", 15));
        Assert.Equal("p-c", d.Result.BrewerId);
        Assert.Equal([17, 3, 17, 17], new[] { "p-a", "p-b", "p-c", "p-d" }.Select(p => LayerZero(s, p)));
    }

    [Fact]
    public void A_copied_override_is_marked_on_the_card_that_copied_it_and_is_held_once()
    {
        var topsy = Override(Topsy);
        var mirror = Cast("Mug Mirror", null, "{}", 2, "p-c", inputs: $$"""{"copied_cast_id": "{{topsy.Id}}"}""") with { ParentCastId = topsy.Id };
        var (s, d) = Advance(Snapshot([3, 17, 17], null, topsy, mirror));
        AssertRollsOff(d, 1, "p-b", "p-c");
        Assert.Equal(mirror.Id, TeaMakerRolloffs.CastAt(s, Round, 1)!.Id);

        (_, d) = Roll(s, ("p-b", 8), ("p-c", 14));
        Assert.Equal("p-b", d.Result.BrewerId);
    }

    [Fact]
    public void After_three_minutes_the_missing_roll_is_made_for_them_with_its_crit_draw()
    {
        var (s, _) = Advance(Snapshot([3, 17, 17], null, Override(Topsy)));
        s = SnapshotPatcher.Apply(s, RollSubmission.Manual(s, Round, "p-b", 8).Writes);
        Assert.Null(StallCheck.Check(s, Now.AddMinutes(2.99)));

        var d = StallEnforcement.Decide(s with { DbNow = Now.AddMinutes(3) }, Round, new ScriptedDieRoller(1));

        Assert.Equal(["p-c"], Assert.IsType<RollStalledCardRolloff>(d.Result).PlayerIds);
        Assert.Equal("p-c", Assert.Single(d.Writes.OfType<SetRoundResolution>()).BrewerId);
        Assert.Equal(new InsertPendingSpellDraw(Round, "p-c", "nat1"), Assert.Single(d.Writes.OfType<InsertPendingSpellDraw>()));
    }

    [Fact]
    public void The_recap_and_room_view_name_the_roll_off_and_a_scrapped_attempt_keeps_it()
    {
        TeaMakerRolloffView? View(RoundSnapshot s) =>
            RoomViewProjector.Project(s, 1, "p-a", new ViewExtras([], null, null, [], null, null)).Room.ActiveRound!.TeaMakerRolloff;

        var s = Snapshot([3, 9, 17], [1, 5, 5], Override(Drip));
        Assert.Null(View(s));
        (s, _) = Advance(s);
        Assert.Equal(new TeaMakerRolloffView(OverridePick.Modifier, Drip), View(s));

        foreach (var (player, value) in new[] { ("p-b", 8), ("p-c", 14) })
            s = SnapshotPatcher.Apply(s, RollSubmission.Manual(s, Round, player, value).Writes);
        var (resolved, d) = Advance(s);
        var stored = Assert.Single(d.Writes.OfType<SetRoundTraceAndSummary>());
        var recap = RoundRecapPreview.Build(resolved, resolved.Rounds.Single(), new StoredResolution(Json(stored.TraceJson), Json(stored.SummaryJson)));

        Assert.Equal(LayerZeroOutcomeKind.Brewer, recap.LayerZeroOutcome);
        Assert.Equal([1], recap.TeaMakerRolloffLayers);
        var held = Assert.Single(Assert.Single(recap.Trace, t => t.DisplayKind == "tea_maker_override").Extras!["tea_maker_rolloffs"].EnumerateArray());
        Assert.Equal("modifier", held.GetProperty("pick").GetString());
        Assert.Equal(["p-b:8", "p-c:14"], held.GetProperty("rolls").EnumerateArray()
            .Select(r => $"{r.GetProperty("player_id").GetString()}:{r.GetProperty("value").GetInt32()}"));

        // The snapshot drops the stored Trace, so the scrap has to see the write that made it.
        s = SnapshotPatcher.Apply(s, [.. d.Writes, .. ReplayScrap.Scrap(resolved, Round)]);
        recap = RoundRecapPreview.Build(s, s.Rounds.Single(), new StoredResolution(null, null));
        Assert.Equal([1], Assert.Single(recap.ScrappedGenerations).TeaMakerRolloffLayers);
    }
}
