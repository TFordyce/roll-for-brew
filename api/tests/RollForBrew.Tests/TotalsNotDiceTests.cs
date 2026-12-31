using RollForBrew.Domain.Resolver;
using static RollForBrew.Tests.RolloffRound;

namespace RollForBrew.Tests;

/// <summary>Dunkin Disaster and PG Tipped go by total, not the bare d20 (#718).</summary>
public class TotalsNotDiceTests
{
    private const string BelowCaster = """{"mode": "conditional_chosen", "condition": "target_below_caster", "modifier_gain": 0}""";

    private static int[] Dice(Domain.Snapshot.RoundSnapshot s, params string[] players) => [.. players.Select(p => LayerZero(s, p))];

    [Fact]
    public void Dunkin_Disaster_swaps_the_highest_and_lowest_totals_but_only_their_dice()
    {
        var table = new CardTable();
        table.Play("Dunkin Disaster", "p-a", "roll_swap");
        // Totals: 8, 12, 14, 9. By bare d20 it would swap p-b and p-d.
        var (s, d) = Advance(table.Snapshot([8, 12, 7, 3], [0, 0, 7, 6]));

        Assert.Equal([7, 12, 8, 3], Dice(s, "p-a", "p-b", "p-c", "p-d"));
        Assert.Equal("p-a", d.Result.BrewerId); // 7 +0
    }

    [Theory]
    [InlineData(true, new[] { 5, 9, 12 })] // p-a is on 14 when it's played, so highest.
    [InlineData(false, new[] { 9, 12, 5 })] // p-a's +5 comes afterwards, so p-c is highest.
    public void Dunkin_Disaster_uses_the_modifiers_players_had_when_it_was_played(bool bonusFirst, int[] dice)
    {
        var table = new CardTable();
        if (bonusFirst) table.Modify("p-a", 5);
        table.Play("Dunkin Disaster", "p-b", "roll_swap");
        if (!bonusFirst) table.Modify("p-a", 5);

        var (s, _) = Advance(table.Snapshot([9, 5, 12]));

        Assert.Equal(dice, Dice(s, "p-a", "p-b", "p-c"));
    }

    [Fact]
    public void Dunkin_Disaster_leaves_the_dice_alone_when_everyone_is_level()
    {
        var table = new CardTable();
        table.Play("Dunkin Disaster", "p-a", "roll_swap");
        var (s, d) = Advance(table.Snapshot([8, 6], [0, 2]));

        Assert.Equal([8, 6], Dice(s, "p-a", "p-b"));
        Assert.Equal(["p-a", "p-b"], d.Result.TiedPlayerIds); // An ordinary tie for lowest.
        Assert.False(d.Result.Rolloff);
    }

    [Theory]
    [InlineData(new[] { 10, 12, 3 }, new[] { 4, 0, 0 }, "p-b")] // 12 is below 10 +4.
    [InlineData(new[] { 12, 10, 3 }, new[] { 0, 4, 0 }, "p-c")] // 10 +4 isn't below 12.
    [InlineData(new[] { 12, 10, 3 }, new[] { 0, 2, 0 }, "p-c")] // Level isn't lower.
    [InlineData(new[] { 20, 15, 3 }, new[] { -9, 3, 0 }, "p-b")] // Everything is below a nat 20.
    public void PG_Tipped_compares_totals(int[] rolls, int[] modifiers, string brewer)
    {
        var table = new CardTable();
        table.Play("PG Tipped", "p-a", "tea_maker_override", BelowCaster, "p-b", reaction: false);
        var (_, d) = Advance(table.Snapshot(rolls, modifiers));

        Assert.Equal(brewer, d.Result.BrewerId);
    }
}
