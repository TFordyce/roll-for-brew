using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.RoomView;
using RollForBrew.Domain.Snapshot;
using static RollForBrew.Tests.RolloffRound;

namespace RollForBrew.Tests;

/// <summary>Broken Biscuit (#716): the lowest roller adds the highest modifier on the table to their roll.</summary>
public class BrokenBiscuitTests
{
    private readonly CardTable _table = new();

    private SpellCastRow Biscuit() => _table.Play("Broken Biscuit", "p-c", "lowest_gains_highest_modifier");

    private static decimal Modifier(Decision<AdvanceOutcome> d, string player)
    {
        var summary = Json(Assert.Single(d.Writes.OfType<SetRoundTraceAndSummary>()).SummaryJson);
        return summary.EnumerateArray().Single(p => p.GetProperty("player_id").GetString() == player).GetProperty("composed").GetDecimal();
    }

    [Fact]
    public void The_lowest_total_adds_the_highest_modifier_on_the_table_to_their_own()
    {
        Biscuit();
        // Totals 11, 5, 14. p-b is lowest, though p-a has the lowest d20. p-a's +9 is the highest modifier.
        var (_, d) = Advance(_table.Snapshot([2, 3, 13], [9, 2, 1]));

        Assert.Equal(11, Modifier(d, "p-b"));
        Assert.Equal(9, Modifier(d, "p-a"));
        Assert.Equal("p-a", d.Result.BrewerId);
    }

    [Theory]
    [InlineData(true, 6)]
    [InlineData(false, 1)] // p-a's bonus came too late to be the highest.
    public void It_uses_the_modifiers_players_have_when_it_is_played(bool bonusFirst, int expected)
    {
        if (bonusFirst) _table.Modify("p-a", 5);
        Biscuit();
        if (!bonusFirst) _table.Modify("p-a", 5);
        Assert.Equal(expected, Modifier(Advance(_table.Snapshot([12, 3, 13], [1, 0, 0])).Decision, "p-b"));
    }

    [Theory]
    [InlineData(6, 15, "p-a", "p-b")]
    [InlineData(15, 6, "p-b", "p-a")]
    public void Players_tied_for_lowest_roll_off_and_the_lowest_gets_the_bonus(int a, int b, string gains, string misses)
    {
        Biscuit();
        var (s, d) = Advance(_table.Snapshot([5, 3, 13], [0, 2, 4]));
        AssertRollsOff(d, 1, "p-a", "p-b");
        var view = RoomViewProjector.Project(s, 1, "p-a", new ViewExtras([], null, null, [], null, null)).Room.ActiveRound!.TeaMakerRolloff;
        Assert.Equal(new TeaMakerRolloffView(OverridePick.Bonus, "Broken Biscuit"), view);

        (_, d) = Roll(s, ("p-a", a), ("p-b", b));

        Assert.Equal(gains == "p-a" ? 4 : 6, Modifier(d, gains));
        Assert.Equal(misses == "p-a" ? 0 : 2, Modifier(d, misses));
        Assert.Equal(misses, d.Result.BrewerId);
        Assert.Equal(0, d.Result.Layer);
    }

    [Fact]
    public void A_tied_roll_off_goes_again()
    {
        Biscuit();
        var (s, _) = Advance(_table.Snapshot([5, 5, 13], [0, 0, 4]));
        (s, var d) = Roll(s, ("p-a", 7), ("p-b", 7));
        AssertRollsOff(d, 2, "p-a", "p-b");
        (_, d) = Roll(s, ("p-a", 3), ("p-b", 7));
        Assert.Equal("p-b", d.Result.BrewerId);
    }

    [Fact]
    public void Another_card_can_roll_off_after_it()
    {
        _table.Play("Topsy-Tea", "p-a", "tea_maker_override", """{"mode": "highest_roll"}""", reaction: false);
        Biscuit();
        var (s, d) = Advance(_table.Snapshot([5, 5, 13, 13], [0, 0, 0, 0]));
        AssertRollsOff(d, 1, "p-a", "p-b");
        (s, d) = Roll(s, ("p-a", 3), ("p-b", 7));
        AssertRollsOff(d, 2, "p-c", "p-d");
        (_, d) = Roll(s, ("p-c", 9), ("p-d", 4));
        Assert.Equal("p-d", d.Result.BrewerId);
    }

    [Fact]
    public void Calami_Teas_d4_is_rolled_once_however_many_roll_offs_follow()
    {
        _table.Play("Calami-Tea", "p-d", "per_round_dice_tick", """{"die": 4, "sign": -1}""", "p-c", duration: 3, lasting: true, reaction: false);
        Biscuit();
        var (s, d) = Advance(_table.Snapshot([5, 5, 13, 14], [0, 0, 0, 4]), new ScriptedDieRoller(3));
        Assert.Equal(1, d.Result.Layer);
        (_, d) = Roll(s, ("p-a", 3), ("p-b", 7)); // Throws if anything rolls again.
        Assert.Equal("p-b", d.Result.BrewerId);
        Assert.DoesNotContain(d.Writes, w => w is InsertSpellCast);
    }

    [Fact]
    public void Cancelling_it_gives_nobody_the_bonus()
    {
        _table.Play("Tannin Tantrum", "p-a", "contested_negate", inputs: """{"dc_d20": 15, "dc": 5}""", answering: Biscuit().Id, role: "CARD");
        Assert.Equal(2, Modifier(Advance(_table.Snapshot([2, 3, 13], [9, 2, 1])).Decision, "p-b"));
    }
}
