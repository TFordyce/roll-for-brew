using System.Text.Json;
using RollForBrew.Domain;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Recap;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.RoomView;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests;

/// <summary>Swap Roll-offs (#707), played through <see cref="AdvanceRound"/> with each write carried into the next snapshot.</summary>
public class SwapRolloffTests
{
    private static readonly Guid Room = Guid.NewGuid();
    private static readonly Guid Round = Guid.NewGuid();
    private static readonly Guid Window = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 10, 37, 0, TimeSpan.Zero);
    private static readonly SpellCardRow Dunkin = new(Guid.NewGuid(), "Dunkin Disaster", "R", "TABLE", "rare", "", null, null);
    private static readonly SpellCardRow Kettle = new(Guid.NewGuid(), "Cast-Iron Kettle", "A", "SELF", "rare", "", null, "positive");

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>A closed round whose Reaction Window has closed, with p-a, p-b, ... on the given rolls.</summary>
    private static RoundSnapshot Snapshot(int[] rolls, bool negated = false, string? otherKind = null, int[]? modifiers = null)
    {
        var players = rolls.Select((_, i) => $"p-{(char)('a' + i)}").ToList();
        var instance = new DeckInstanceRow(Guid.NewGuid(), Dunkin.Id, "in_deck", null);
        SpellCastRow Cast(string kind, long seq, bool isNegated) => new(
            Guid.NewGuid(), Round, "p-a", instance.Id, null, false, kind, Json("{}"), null, Now,
            Window, isNegated, seq, "TABLE", Json("{}"), null, null, null, 0, null);

        List<SpellCastRow> casts = [Cast("roll_swap", 1, negated)];
        if (otherKind is not null)
            casts.Add(Cast(otherKind, 2, false) with { TargetPlayerId = otherKind == "forced_reroll" ? "p-a" : null });

        return new RoundSnapshot(
            Room, Now, [new RoomRow(Room, false)],
            [new RoundRow(Round, Room, "p-a", "closed", Now, null, Now, null, null, 0, 0, 0, [], null, null, null)],
            [.. players.Select(p => new RoundParticipantRow(Round, p, Now, null))], [],
            [.. players.Select((p, i) => new RollRow(Round, p, 0, rolls[i], "in_app", modifiers?[i] ?? 0, Now, null, false, 0))],
            casts, [], [instance], [Dunkin, Kettle], [],
            [.. players.Select((p, i) => new RoomPlayerRow(Room, p, modifiers?[i] ?? 0))], [],
            [new ReactionWindowRow(Window, Round, 0, "closed", 1, Now, Now, Now)]);
    }

    private static (RoundSnapshot After, Decision<AdvanceOutcome> Decision) Advance(RoundSnapshot s, IDieRoller? dice = null)
    {
        var d = AdvanceRound.Decide(s, Round, AdvanceRound.Entry.Advance, dice ?? new NoDiceRoller());
        return (SnapshotPatcher.Apply(s, d.Writes), d);
    }

    /// <summary>The players of the current Layer roll these numbers, and the round advances.</summary>
    private static (RoundSnapshot After, Decision<AdvanceOutcome> Decision) Roll(RoundSnapshot s, params (string Player, int Value)[] rolls)
    {
        foreach (var (player, value) in rolls)
            s = SnapshotPatcher.Apply(s, RollSubmission.Manual(s, Round, player, value).Writes);
        return Advance(s);
    }

    private static int LayerZero(RoundSnapshot s, string player) =>
        s.Rolls.Single(r => r.Layer == 0 && r.PlayerId == player).Value;

    private static void AssertRollsOff(Decision<AdvanceOutcome> d, int layer, params string[] players)
    {
        Assert.Equal("tie", d.Result.Outcome);
        Assert.Equal(true, d.Result.Rolloff);
        Assert.Equal(layer, d.Result.Layer);
        Assert.Equal(players, d.Result.TiedPlayerIds);
        Assert.DoesNotContain(d.Writes, w => w is SetRollValue or SetRoundTraceAndSummary);
    }

    [Theory]
    [InlineData(8, 14, "p-b")]
    [InlineData(14, 8, "p-c")]
    public void Players_tied_for_highest_roll_off_and_the_lower_roll_is_swapped_whatever_their_ids(int b, int c, string swapped)
    {
        var (s, d) = Advance(Snapshot([1, 17, 17]));
        AssertRollsOff(d, 1, "p-b", "p-c");
        Assert.Equal("layer-tied", Assert.Single(d.Events).Name);

        (s, d) = Roll(s, ("p-b", b), ("p-c", c));

        Assert.Equal("brewer", d.Result.Outcome);
        Assert.Equal(swapped, d.Result.BrewerId);
        Assert.Equal(17, LayerZero(s, "p-a"));
        Assert.Equal(1, LayerZero(s, swapped));
        Assert.Equal(17, LayerZero(s, swapped == "p-b" ? "p-c" : "p-b"));
        Assert.Equal(0, d.Result.Layer);
        Assert.Equal(["layer-rolls-revealed:1", "round-revealed:0"], d.Events.Select(e => $"{e.Name}:{e.Payload["layer"]}"));
        Assert.Equal([17, 1], d.Result.Rolls!.Where(r => r.PlayerId == "p-a" || r.PlayerId == swapped).Select(r => r.Value));
    }

    [Theory]
    [InlineData(8, 14, "p-c")]
    [InlineData(14, 8, "p-b")]
    public void Players_tied_for_lowest_roll_off_and_the_higher_roll_is_swapped_whatever_their_ids(int b, int c, string swapped)
    {
        var (s, d) = Advance(Snapshot([17, 4, 4]));
        AssertRollsOff(d, 1, "p-b", "p-c");

        (s, d) = Roll(s, ("p-b", b), ("p-c", c));

        Assert.Equal(17, LayerZero(s, swapped));
        Assert.Equal(4, LayerZero(s, "p-a"));
        // p-a and the loser are now both on 4, which is an ordinary tie for who brews.
        Assert.Equal("tie", d.Result.Outcome);
        Assert.Equal(false, d.Result.Rolloff);
        Assert.Equal(2, d.Result.Layer);
        Assert.Equal(new[] { "p-a", swapped == "p-b" ? "p-c" : "p-b" }, d.Result.TiedPlayerIds);
    }

    [Fact]
    public void A_tie_break_after_a_swap_roll_off_names_the_brewer_and_leaves_the_first_rolls_alone()
    {
        var (s, _) = Advance(Snapshot([17, 4, 4]));
        (s, _) = Roll(s, ("p-b", 14), ("p-c", 8));
        var before = s.Rolls.Where(r => r.Layer == 0).ToList();

        (s, var d) = Roll(s, ("p-a", 9), ("p-c", 3));

        Assert.Equal("brewer", d.Result.Outcome);
        Assert.Equal("p-c", d.Result.BrewerId);
        Assert.Equal(2, d.Result.Layer);
        Assert.Equal(before, s.Rolls.Where(r => r.Layer == 0));
    }

    [Fact]
    public void Ties_at_both_ends_are_settled_one_after_the_other_before_the_swap()
    {
        var (s, d) = Advance(Snapshot([3, 3, 18, 18]));
        AssertRollsOff(d, 1, "p-c", "p-d");
        (s, d) = Roll(s, ("p-c", 10), ("p-d", 2));
        AssertRollsOff(d, 2, "p-a", "p-b");
        (s, _) = Roll(s, ("p-a", 6), ("p-b", 11));

        Assert.Equal([3, 18, 18, 3], new[] { "p-a", "p-b", "p-c", "p-d" }.Select(p => LayerZero(s, p)));
    }

    [Fact]
    public void Only_the_players_tied_on_the_deciding_roll_roll_again()
    {
        var (s, d) = Advance(Snapshot([1, 17, 17, 17]));
        AssertRollsOff(d, 1, "p-b", "p-c", "p-d");
        (s, d) = Roll(s, ("p-b", 5), ("p-c", 5), ("p-d", 12));
        AssertRollsOff(d, 2, "p-b", "p-c");
        (_, d) = Roll(s, ("p-b", 9), ("p-c", 4));

        Assert.Equal("p-c", d.Result.BrewerId);
    }

    [Fact]
    public void The_roll_off_compares_the_bare_dice_not_the_modifiers()
    {
        var (s, _) = Advance(Snapshot([1, 17, 17], modifiers: [0, 10, 0]));
        (_, var d) = Roll(s, ("p-b", 5), ("p-c", 6));

        Assert.Equal("p-b", d.Result.BrewerId);
    }

    [Fact]
    public void No_tie_swaps_at_once()
    {
        var (s, d) = Advance(Snapshot([17, 6, 12]));

        Assert.Equal("brewer", d.Result.Outcome);
        Assert.Equal([6, 17, 12], new[] { "p-a", "p-b", "p-c" }.Select(p => LayerZero(s, p)));
        Assert.Empty(SwapRolloffs.Of(s, Round));
    }

    [Fact]
    public void Everyone_on_the_same_roll_needs_no_roll_off_and_swaps_nothing()
    {
        var (s, d) = Advance(Snapshot([9, 9, 9]));

        Assert.Equal(false, d.Result.Rolloff);
        Assert.Equal(["p-a", "p-b", "p-c"], d.Result.TiedPlayerIds);
        Assert.Empty(SwapRolloffs.Of(s, Round));
        Assert.DoesNotContain(d.Writes, w => w is SetRollValue);
    }

    [Fact]
    public void A_countered_swap_holds_no_roll_off()
    {
        var (_, d) = Advance(Snapshot([1, 17, 17], negated: true));

        Assert.Equal("brewer", d.Result.Outcome);
        Assert.Equal("p-a", d.Result.BrewerId);
    }

    [Fact]
    public void A_ward_on_the_player_the_roll_off_picks_cancels_the_whole_swap()
    {
        var s = Snapshot([1, 17, 17]);
        var instance = new DeckInstanceRow(Guid.NewGuid(), Kettle.Id, "in_deck", null);
        var ward = Json("""{"domain": ["roll"], "polarity": ["negative"]}""");
        var cast = new SpellCastRow(Guid.NewGuid(), Round, "p-b", instance.Id, "p-b", false, "ward", ward, null, Now,
            null, false, 0, "CASTER", Json("{}"), null, null, null, 0, null);
        s = s with
        {
            SpellCasts = [cast, .. s.SpellCasts],
            DeckInstances = [.. s.DeckInstances, instance],
            ActiveEffects = [new ActiveEffectRow(Guid.NewGuid(), Room, "p-b", "p-b", cast.Id, Kettle.Id, "ward", ward, null, Now, false, null)],
        };

        (s, _) = Advance(s);
        (s, var d) = Roll(s, ("p-b", 2), ("p-c", 9));

        Assert.Equal("p-a", d.Result.BrewerId);
        Assert.Equal([1, 17, 17], new[] { "p-a", "p-b", "p-c" }.Select(p => LayerZero(s, p)));
        // The roll-off still shows, on the step that says the ward blocked the swap.
        Assert.Contains("\"swap_rolloffs\"", Assert.Single(d.Writes.OfType<SetRoundTraceAndSummary>()).TraceJson);
    }

    [Fact]
    public void A_chosen_pair_swap_waits_for_the_roll_off_then_applies_to_the_swapped_rolls()
    {
        var s = Snapshot([1, 17, 17], otherKind: "roll_pair_transform");
        s = s with { SpellCasts = [.. s.SpellCasts.Select(c => c.EffectKind == "roll_pair_transform" ? c with { CastInputs = Json("""{"pair": ["p-a", "p-b"]}""") } : c)] };

        (s, var d) = Advance(s);
        Assert.DoesNotContain(d.Writes, w => w is SetRollValue);
        (s, _) = Roll(s, ("p-b", 3), ("p-c", 9));

        // Dunkin makes it 17, 1, 17; the pair then swaps p-a and p-b back.
        Assert.Equal([1, 17, 17], new[] { "p-a", "p-b", "p-c" }.Select(p => LayerZero(s, p)));
    }

    [Fact]
    public void Excluding_one_tied_player_leaves_the_other_to_be_swapped()
    {
        var (s, _) = Advance(Snapshot([1, 17, 17]));
        s = SnapshotPatcher.Apply(s, RoundLifecycle.Exclude(s, Round, "p-b", 1).Writes);
        (_, var d) = Roll(s, ("p-c", 19));

        Assert.Equal("p-c", d.Result.BrewerId);
    }

    [Fact]
    public void Excluding_everyone_tied_holds_the_roll_off_again()
    {
        var (s, _) = Advance(Snapshot([1, 17, 17]));
        foreach (var p in new[] { "p-b", "p-c" })
            s = SnapshotPatcher.Apply(s, RoundLifecycle.Exclude(s, Round, p, 1).Writes);

        AssertRollsOff(Advance(s).Decision, 2, "p-b", "p-c");
    }

    [Fact]
    public void A_flip_before_the_roll_off_is_not_flipped_back_when_the_round_resumes()
    {
        // 4, 4, 20 flips to 17, 17, 1.
        var (s, d) = Advance(Snapshot([4, 4, 20], otherKind: "roll_flip"));
        Assert.Equal(["p-a", "p-b"], d.Result.TiedPlayerIds);
        Assert.Equal([17, 17, 1], new[] { "p-a", "p-b", "p-c" }.Select(p => LayerZero(s, p)));

        (s, _) = Roll(s, ("p-a", 3), ("p-b", 9));

        Assert.Equal([1, 17, 17], new[] { "p-a", "p-b", "p-c" }.Select(p => LayerZero(s, p)));
    }

    [Fact]
    public void A_forced_reroll_that_makes_the_tie_is_rolled_once()
    {
        var dice = new ScriptedDieRoller(17);
        var (s, d) = Advance(Snapshot([5, 17, 2], otherKind: "forced_reroll"), dice);
        Assert.Equal(["p-a", "p-b"], d.Result.TiedPlayerIds);

        // Advance rolls with NoDiceRoller from here, so a second reroll would throw.
        (_, d) = Roll(s, ("p-a", 3), ("p-b", 9));

        Assert.Equal("p-a", d.Result.BrewerId);
        Assert.Single(dice.Requests);
    }

    [Fact]
    public void The_round_waits_until_everyone_tied_has_rolled()
    {
        var (s, _) = Advance(Snapshot([1, 17, 17]));
        (_, var d) = Roll(s, ("p-b", 8));

        Assert.Equal("noop", d.Result.Outcome);
        Assert.Empty(d.Writes);
        Assert.Throws<RefusalException>(() => RollSubmission.Manual(s, Round, "p-a", 10));
    }

    [Fact]
    public void A_roll_off_stalled_for_three_minutes_is_rolled_for_whoever_is_missing()
    {
        var (s, _) = Advance(Snapshot([1, 17, 17]));
        s = SnapshotPatcher.Apply(s, RollSubmission.Manual(s, Round, "p-b", 8).Writes);
        Assert.Null(StallCheck.Check(s, Now.AddMinutes(2.99)));
        Assert.Equal(Now.AddMinutes(3), RoomViewProjector.Project(s, 1, "p-a", new ViewExtras([], null, null, [], null, null)).Room.NextStallDeadline);

        var d = StallEnforcement.Decide(s with { DbNow = Now.AddMinutes(3) }, Round, new ScriptedDieRoller(3));

        var action = Assert.IsType<RollStalledSwapRolloff>(d.Result);
        Assert.Equal(["p-c"], action.PlayerIds);
        Assert.Equal("p-c", Assert.Single(d.Writes.OfType<SetRoundResolution>()).BrewerId);
        Assert.DoesNotContain(d.Writes, w => w is ExcludeParticipant);
    }

    [Fact]
    public void A_nat_1_or_nat_20_rolled_for_a_stalled_player_earns_them_the_draw()
    {
        var (s, _) = Advance(Snapshot([3, 17, 17, 17]));

        var d = StallEnforcement.Decide(s with { DbNow = Now.AddMinutes(3) }, Round, new ScriptedDieRoller(1, 12, 20));

        Assert.Equal([new InsertPendingSpellDraw(Round, "p-b", "nat1"), new InsertPendingSpellDraw(Round, "p-d", "nat20")],
            d.Writes.OfType<InsertPendingSpellDraw>());
    }

    [Fact]
    public void A_tie_break_after_a_swap_roll_off_keeps_the_five_minute_clock()
    {
        var (s, _) = Advance(Snapshot([17, 4, 4]));
        (s, _) = Roll(s, ("p-b", 14), ("p-c", 8));

        Assert.Null(StallCheck.Check(s, Now.AddMinutes(4.99)));
        Assert.IsType<ExcludeStalledRollers>(StallCheck.Check(s, Now.AddMinutes(5)));
    }

    [Fact]
    public void The_recap_reports_the_roll_off_and_does_not_call_it_a_tie_for_tea_maker()
    {
        var (s, _) = Advance(Snapshot([1, 17, 17]));
        (s, var d) = Roll(s, ("p-b", 8), ("p-c", 14));
        var stored = Assert.Single(d.Writes.OfType<SetRoundTraceAndSummary>());

        var recap = RoundRecapPreview.Build(
            s, s.Rounds.Single(r => r.Id == Round), new StoredResolution(Json(stored.TraceJson), Json(stored.SummaryJson)));

        Assert.Equal(LayerZeroOutcomeKind.Brewer, recap.LayerZeroOutcome);
        Assert.Equal([new RecapSwapRolloff(1, SwapEnd.High)], recap.SwapRolloffs);
        var swaps = recap.Trace.Where(t => t.DisplayKind == "roll_swap").ToList();
        Assert.Equal(["p-a", "p-b"], swaps.Select(t => t.TargetPlayer));
        Assert.Null(swaps[0].Extras);
        var held = Assert.Single(swaps[1].Extras!["swap_rolloffs"].EnumerateArray());
        Assert.Equal(["p-b:8", "p-c:14"], held.GetProperty("rolls").EnumerateArray()
            .Select(r => $"{r.GetProperty("player_id").GetString()}:{r.GetProperty("value").GetInt32()}"));
    }

    [Fact]
    public void A_scrapped_attempt_keeps_its_roll_off_in_the_recap()
    {
        var (s, _) = Advance(Snapshot([1, 17, 17]));
        foreach (var (player, value) in new[] { ("p-b", 8), ("p-c", 14) })
            s = SnapshotPatcher.Apply(s, RollSubmission.Manual(s, Round, player, value).Writes);
        var (resolved, d) = Advance(s);

        // The snapshot drops the stored Trace, so the scrap has to see the write that made it.
        s = SnapshotPatcher.Apply(s, [.. d.Writes, .. ReplayScrap.Scrap(resolved, Round)]);

        Assert.Empty(SwapRolloffs.Of(s, Round));
        var recap = RoundRecapPreview.Build(s, s.Rounds.Single(), new StoredResolution(null, null));
        Assert.Equal([new RecapSwapRolloff(1, SwapEnd.High)], Assert.Single(recap.ScrappedGenerations).SwapRolloffs);
    }

    [Fact]
    public void The_room_view_says_the_layer_is_a_swap_roll_off_and_only_while_it_is()
    {
        SwapRolloffView? View(RoundSnapshot s) =>
            RoomViewProjector.Project(s, 1, "p-a", new ViewExtras([], null, null, [], null, null)).Room.ActiveRound!.SwapRolloff;

        var s = Snapshot([17, 4, 4]);
        Assert.Null(View(s));
        (s, _) = Advance(s);
        Assert.Equal(new SwapRolloffView(SwapEnd.Low, "Dunkin Disaster"), View(s));
        (s, _) = Roll(s, ("p-b", 14), ("p-c", 8));
        Assert.Equal(2, s.Rounds.Single().CurrentLayer);
        Assert.Null(View(s));
    }
}
