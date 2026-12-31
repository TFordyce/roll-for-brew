using RollForBrew.Domain.Queries;
using static RollForBrew.Tests.RolloffRound;

namespace RollForBrew.Tests;

/// <summary>The core rolling rules (ADR 0014): who is highest and lowest, and how ties are settled.</summary>
public class RollRankingTests
{
    private static List<RollEntry> Entries(int[] rolls, int[] modifiers) =>
        [.. rolls.Select((roll, i) => new RollEntry($"p-{(char)('a' + i)}", roll, modifiers[i]))];

    [Theory]
    [InlineData(new[] { 4, 15, 14 }, new[] { 0, 0, 5 }, new[] { "p-c" }, new[] { "p-a" })]
    [InlineData(new[] { 5, 8, 17 }, new[] { 3, 0, 0 }, new[] { "p-c" }, new[] { "p-a", "p-b" })]
    [InlineData(new[] { 20, 17, 9 }, new[] { -15, 5, 0 }, new[] { "p-a" }, new[] { "p-c" })] // A nat 20 is highest whatever its total.
    [InlineData(new[] { 1, 9, 8 }, new[] { 15, 0, 0 }, new[] { "p-b" }, new[] { "p-a" })] // A nat 1 is lowest whatever its total.
    [InlineData(new[] { 1, 1, 9 }, new[] { 0, 5, 0 }, new[] { "p-c" }, new[] { "p-a", "p-b" })]
    [InlineData(new[] { 20, 20, 9 }, new[] { 0, 5, 0 }, new[] { "p-a", "p-b" }, new[] { "p-c" })]
    [InlineData(new[] { 20, 20 }, new[] { 0, 5 }, new[] { "p-a", "p-b" }, new[] { "p-a", "p-b" })]
    [InlineData(new int[0], new int[0], new string[0], new string[0])]
    public void Ranks_by_total_unless_a_natural_decides_it(int[] rolls, int[] modifiers, string[] highest, string[] lowest)
    {
        Assert.Equal(highest, RollRanking.Highest(Entries(rolls, modifiers)));
        Assert.Equal(lowest, RollRanking.Lowest(Entries(rolls, modifiers)));
    }

    [Theory]
    [InlineData(5, 0, 4, 2, true)]
    [InlineData(4, 2, 5, 0, false)]
    [InlineData(5, 1, 6, 0, false)] // Level isn't lower.
    [InlineData(1, 15, 2, 0, true)]
    [InlineData(19, 9, 20, -9, true)]
    public void Lower_compares_totals_unless_a_natural_decides_it(int a, int aModifier, int b, int bModifier, bool lower) =>
        Assert.Equal(lower, RollRanking.IsLower(new RollEntry("p-a", a, aModifier), new RollEntry("p-b", b, bModifier)));

    [Theory]
    [InlineData(new[] { 4, 9, 11 }, new[] { 0, 6, 0 }, new[] { "p-c" })] // 11 beats 9 +6 to second-lowest.
    [InlineData(new[] { 4, 9, 11 }, new[] { 0, 2, 0 }, new[] { "p-b", "p-c" })]
    [InlineData(new[] { 1, 1, 9 }, new[] { 0, 5, 0 }, new[] { "p-a", "p-b" })]
    [InlineData(new[] { 4 }, new[] { 0 }, new string[0])]
    public void Second_lowest_ranks_the_same_way(int[] rolls, int[] modifiers, string[] second) =>
        Assert.Equal(second, RollRanking.SecondLowest(Entries(rolls, modifiers)));

    [Fact]
    public void A_die_reduced_to_1_is_not_a_natural_1() =>
        Assert.Equal(["p-b"], RollRanking.Lowest([new("p-a", 1, 5, DiceReduced: true), new("p-b", 2, 0)]));

    [Theory]
    [InlineData(new[] { 5, 8, 17 }, new[] { 3, 0, 0 })]
    [InlineData(new[] { 1, 1, 17 }, new[] { 4, 0, 0 })]
    [InlineData(new[] { 20, 20 }, new[] { 4, 0 })]
    public void Tied_players_roll_off_on_bare_d20s_and_the_lowest_makes_tea(int[] rolls, int[] modifiers)
    {
        var (s, d) = Advance(Closed(rolls, modifiers, [], [], []));
        Assert.Equal("tie", d.Result.Outcome);
        Assert.Equal(["p-a", "p-b"], d.Result.TiedPlayerIds);

        (s, d) = Roll(s, ("p-a", 6), ("p-b", 8));

        Assert.Equal("p-a", d.Result.BrewerId);
        Assert.All(s.Rolls.Where(r => r.Layer == 1), r => Assert.Equal(0, r.ModifierSnapshot));
    }

    [Fact]
    public void A_roll_off_that_ties_goes_again()
    {
        var (s, _) = Advance(Closed([5, 8, 17], [3, 0, 0], [], [], []));
        (s, var d) = Roll(s, ("p-a", 7), ("p-b", 7));
        Assert.Equal("tie", d.Result.Outcome);

        (_, d) = Roll(s, ("p-a", 12), ("p-b", 11));

        Assert.Equal("p-b", d.Result.BrewerId);
    }
}
