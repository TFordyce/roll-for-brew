using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;
using static RollForBrew.Tests.RolloffRound;

namespace RollForBrew.Tests;

/// <summary>Tea Party Revolt (#717): whoever is lowest once the dice are final chooses who makes tea.</summary>
public class TeaPartyRevoltTests
{
    private readonly CardTable _table = new();

    public TeaPartyRevoltTests() =>
        _table.Play("Tea Party Revolt", "p-d", "tea_maker_override", """{"mode": "chosen", "picker": "lowest_roller"}""", role: "TABLE", reaction: false);

    private static void AssertPicker(RoundSnapshot s, Decision<AdvanceOutcome> d, string player)
    {
        Assert.Equal(("noop", "revolt_pick_pending"), (d.Result.Outcome, d.Result.Reason));
        Assert.Equal(player, Domain.Queries.RoundQueries.RevoltPick(s, Round)?.RevoltPicker);
        Assert.Contains(d.Events, e => e.Name == "room-changed");
        Assert.DoesNotContain(d.Writes, w => w is SetRoundResolution);
    }

    private static Decision<AdvanceOutcome> Pick(RoundSnapshot s, string player, string target) =>
        Advance(SnapshotPatcher.Apply(s, SpellDice.PickRevoltTarget(s, Round, player, target).Writes)).Decision;

    [Fact]
    public void The_lowest_total_chooses_not_the_lowest_d20()
    {
        var (s, d) = Advance(_table.Snapshot([5, 7, 12, 14], [6, 0, 0, 0]));
        AssertPicker(s, d, "p-b");

        d = Pick(s, "p-b", "p-c");
        Assert.Equal(("brewer", "p-c"), (d.Result.Outcome, d.Result.BrewerId));
        Assert.Equal(4, Assert.Single(d.Writes.OfType<SetRoundResolution>()).BrewerModifierGain);
    }

    [Fact]
    public void Only_the_players_tied_for_lowest_roll_off_and_the_lowest_of_them_chooses()
    {
        var (s, d) = Advance(_table.Snapshot([7, 7, 10, 19]));
        AssertRollsOff(d, 1, "p-a", "p-b");

        (s, d) = Roll(s, ("p-a", 12), ("p-b", 17)); // Above p-c's 10, which doesn't matter.
        AssertPicker(s, d, "p-a");
        Assert.Equal("layer-rolls-revealed", d.Events[0].Name);

        d = Pick(s, "p-a", "p-d");
        Assert.Equal(("brewer", "p-d", 0), (d.Result.Outcome, d.Result.BrewerId, d.Result.Layer));
        Assert.Equal(["round-revealed"], d.Events.Select(e => e.Name)); // The roll-off isn't revealed twice.
    }

    [Fact]
    public void Tying_again_goes_again()
    {
        var (s, _) = Advance(_table.Snapshot([7, 7, 10, 19]));
        (s, var d) = Roll(s, ("p-a", 5), ("p-b", 5));
        AssertRollsOff(d, 2, "p-a", "p-b");
        (s, d) = Roll(s, ("p-a", 9), ("p-b", 2));
        AssertPicker(s, d, "p-b");
    }

    [Fact]
    public void A_reroll_changes_who_chooses_and_happens_once()
    {
        foreach (var p in new[] { "p-a", "p-b", "p-c", "p-d" }) _table.Play("Tea-M Reroll", "p-c", "forced_reroll", target: p, role: "TABLE");
        var (s, d) = Advance(_table.Snapshot([10, 3, 12, 14]), new ScriptedDieRoller(2, 18, 11, 12));
        AssertPicker(s, d, "p-a");

        d = Pick(s, "p-a", "p-b"); // Throws if anything is rolled again.
        Assert.Equal("p-b", d.Result.BrewerId);
        Assert.Equal([2, 18, 11, 12], d.Result.Rolls!.Select(r => r.Value));
    }

    [Fact]
    public void Dunkin_Disaster_changes_who_chooses_and_swaps_once()
    {
        _table.Play("Dunkin Disaster", "p-a", "roll_swap");
        var (s, d) = Advance(_table.Snapshot([10, 3, 18, 14]));
        AssertPicker(s, d, "p-c");

        d = Pick(s, "p-c", "p-a");
        Assert.Equal([10, 18, 3, 14], d.Result.Rolls!.Select(r => r.Value));
    }

    [Fact]
    public void Dunkin_Disaster_still_swaps_once_when_its_own_roll_off_came_first()
    {
        _table.Play("Dunkin Disaster", "p-a", "roll_swap");
        var (s, d) = Advance(_table.Snapshot([10, 3, 18, 18]));
        AssertRollsOff(d, 1, "p-c", "p-d");
        (s, d) = Roll(s, ("p-c", 4), ("p-d", 9));
        AssertPicker(s, d, "p-c");
        d = Pick(s, "p-c", "p-a");
        Assert.Equal([10, 18, 3, 18], d.Result.Rolls!.Select(r => r.Value));
    }

    [Fact]
    public void Calami_Teas_d4_is_rolled_once()
    {
        _table.Play("Calami-Tea", "p-d", "per_round_dice_tick", """{"die": 4, "sign": -1}""", "p-c", duration: 3, lasting: true, reaction: false);
        var (s, d) = Advance(_table.Snapshot([5, 9, 7, 14]), new ScriptedDieRoller(3));
        AssertPicker(s, d, "p-c"); // 7 - 3
        Assert.Equal("p-a", Pick(s, "p-c", "p-a").Result.BrewerId);
    }

    [Fact]
    public void Nobody_chooses_when_a_later_override_wins()
    {
        _table.Play("Brew IOU", "p-a", "tea_maker_override", """{"mode": "chosen"}""", "p-c", reaction: false);
        var (_, d) = Advance(_table.Snapshot([5, 7, 12, 14]));
        Assert.Equal("p-c", d.Result.BrewerId);
    }

    [Fact]
    public void Nobody_chooses_when_the_card_was_cancelled()
    {
        var revolt = _table.Snapshot([1]).SpellCasts.Single();
        _table.Play("Tannin Tantrum", "p-a", "contested_negate", inputs: """{"dc_d20": 19, "dc": 2}""", answering: revolt.Id, role: "CARD");
        var (_, d) = Advance(_table.Snapshot([5, 7, 12, 14]));
        Assert.Equal(("brewer", "p-a"), (d.Result.Outcome, d.Result.BrewerId));
    }

    [Fact]
    public void An_abandoned_choice_leaves_the_lowest_roller_making_tea_on_the_same_dice()
    {
        foreach (var p in new[] { "p-a", "p-b" }) _table.Play("Milk First?", "p-c", "forced_reroll", target: p);
        var (s, _) = Advance(_table.Snapshot([10, 3, 12, 14]), new ScriptedDieRoller(2, 18));

        var d = StallEnforcement.Decide(s with { DbNow = Now.AddMinutes(5) }, Round, new NoDiceRoller());

        Assert.Equal("p-a", Assert.Single(d.Writes.OfType<SetRoundResolution>()).BrewerId);
    }
}
