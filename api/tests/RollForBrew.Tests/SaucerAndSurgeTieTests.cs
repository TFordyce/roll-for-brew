using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using static RollForBrew.Tests.RolloffRound;

namespace RollForBrew.Tests;

/// <summary>Inscribed Saucer and Wild Brew Surge's 5 roll off ties, and the Saucer goes by who rolled the number (#725).</summary>
public class SaucerAndSurgeTieTests
{
    private readonly CardTable _table = new();

    private void Saucer(int number) =>
        _table.Play("Inscribed Saucer", "p-a", "declared_number_tea_maker", $$"""{"number": {{number}}}""", role: "TABLE", duration: 1, lasting: true, reaction: false);

    [Theory]
    [InlineData(4, 15, "p-b")]
    [InlineData(15, 4, "p-c")]
    public void Players_who_both_rolled_the_number_roll_off_and_the_lowest_makes_tea(int b, int c, string brewer)
    {
        Saucer(12);
        var (s, d) = Advance(_table.Snapshot([2, 12, 12]));
        AssertRollsOff(d, 1, "p-b", "p-c");
        (_, d) = Roll(s, ("p-b", b), ("p-c", c));
        Assert.Equal(brewer, d.Result.BrewerId);
        Assert.Equal(0, d.Result.Layer);
    }

    [Theory]
    [InlineData("swap", 12, 5)]
    [InlineData("max", 12, 5)]
    public void A_player_given_the_number_by_a_swap_or_a_link_did_not_roll_it(string op, int b, int c)
    {
        Saucer(12);
        _table.Play("Brew-tal Swap", "p-c", "roll_pair_transform", $$"""{"op": "{{op}}"}""", "p-b", """{"pair": ["p-c", "p-b"]}""");
        Assert.Equal("p-b", Advance(_table.Snapshot([2, b, c])).Decision.Result.BrewerId);
    }

    [Fact]
    public void A_flip_neither_takes_nor_gives_the_number()
    {
        Saucer(12);
        _table.Play("Zariel's Fall", "p-c", "roll_flip", role: "TABLE");
        Assert.Equal("p-b", Advance(_table.Snapshot([2, 12, 9])).Decision.Result.BrewerId); // p-c's 9 flips to 12.
    }

    [Theory]
    [InlineData(new[] { 2, 5, 9 }, 12, "p-b")] // Rerolled into it.
    [InlineData(new[] { 2, 12, 9 }, 5, "p-a")] // Rerolled out of it, so the lowest roller brews.
    public void A_reroll_counts_as_rolling_it(int[] rolls, int reroll, string brewer)
    {
        Saucer(12);
        _table.Play("Milk First?", "p-c", "forced_reroll", target: "p-b");
        Assert.Equal(brewer, Advance(_table.Snapshot(rolls), new ScriptedDieRoller(reroll)).Decision.Result.BrewerId);
    }

    [Fact]
    public void A_roll_a_card_fixed_was_not_rolled()
    {
        Saucer(10);
        _table.Play("Steady Hand", "p-b", "fixed_roll", """{"value": 10}""", "p-b",
            """{"roll_transform": {"kind": "fixed_roll", "order": 0, "players": [{"player_id": "p-b", "before": 10, "after": 10}]}}""", role: "CASTER", reaction: false);
        Assert.Equal("p-a", Advance(_table.Snapshot([2, 10, 9])).Decision.Result.BrewerId);
    }

    private void Surge(string highest, string lowest) =>
        _table.Play("Wild Brew Surge", "p-a", "wild_dispatch", $$"""{"highest": [{{highest}}], "lowest": [{{lowest}}]}""", role: "WILD", reaction: false);

    [Fact]
    public void Each_tied_end_rolls_off_and_the_higher_roll_comes_out_ahead()
    {
        Surge("\"p-a\", \"p-b\"", "\"p-c\", \"p-d\"");
        var (s, d) = Advance(_table.Snapshot([9, 10, 11, 12], [5, 5, 1, 1]));
        AssertRollsOff(d, 1, "p-a", "p-b");
        (s, d) = Roll(s, ("p-a", 3), ("p-b", 8)); // p-a loses the 5.
        AssertRollsOff(d, 2, "p-c", "p-d");
        (_, d) = Roll(s, ("p-c", 3), ("p-d", 8)); // p-d is given it.

        var moves = d.Writes.OfType<InsertSpellCast>().Select(w => (w.Row.TargetPlayerId, w.Row.EffectParams!.Value.GetProperty("delta").GetInt32()));
        Assert.Equal([("p-a", -4), ("p-d", 4)], moves);
        Assert.Equal("p-a", d.Result.BrewerId); // 9 +1 against 10 +5, 11 +1 and 12 +5.
    }

    [Fact]
    public void Protection_on_whoever_the_roll_off_picks_stops_the_swap()
    {
        _table.Play("Bag for Life", "p-b", "ward", """{"domain": ["modifier"], "polarity": ["positive", "negative"]}""", "p-b", lasting: true, reaction: false);
        Surge("\"p-a\", \"p-b\"", "\"p-c\"");
        var (s, _) = Advance(_table.Snapshot([9, 10, 11], [5, 5, 1]));
        var (_, d) = Roll(s, ("p-a", 8), ("p-b", 3));
        Assert.DoesNotContain(d.Writes, w => w is InsertSpellCast);
    }

    [Fact]
    public void A_reroll_after_a_card_fixed_the_roll_counts()
    {
        Saucer(12);
        _table.Play("Steady Hand", "p-b", "fixed_roll", """{"value": 10}""", "p-b",
            """{"roll_transform": {"kind": "fixed_roll", "order": 0, "players": [{"player_id": "p-b", "before": 4, "after": 10}]}}""", role: "CASTER", reaction: false);
        _table.Play("Milk First?", "p-a", "forced_reroll", target: "p-b");
        Assert.Equal("p-b", Advance(_table.Snapshot([2, 10, 9]), new ScriptedDieRoller(12)).Decision.Result.BrewerId);
    }
}
