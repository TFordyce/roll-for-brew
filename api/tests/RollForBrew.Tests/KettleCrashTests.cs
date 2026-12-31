using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;
using static RollForBrew.Tests.RolloffRound;

namespace RollForBrew.Tests;

/// <summary>Kettle Crash, and Wild Brew Surge's 1 (#723): every modifier goes to 0 for good, unless it's cancelled or protected.</summary>
public class KettleCrashTests
{
    private const string ModifierWard = """{"domain": ["modifier"], "polarity": ["positive", "negative"]}""";

    private readonly CardTable _table = new();

    private SpellCastRow Crash() => _table.Play("Kettle Crash", "p-a", "reset_persistent_modifier", role: "TABLE", tier: "epic", reaction: false);

    /// <summary>The rest-of-day changes the round writes, by player.</summary>
    private static Dictionary<string, int> Lasting(Decision<AdvanceOutcome> d) => d.Writes.OfType<InsertSpellCast>()
        .Where(w => w.Row.EffectKind == "persistent_modifier_transfer")
        .GroupBy(w => w.Row.TargetPlayerId!).ToDictionary(g => g.Key, g => g.Sum(w => w.Row.EffectParams!.Value.GetProperty("delta").GetInt32()));

    private static List<int> Composed(Decision<AdvanceOutcome> d) =>
        [.. Json(Assert.Single(d.Writes.OfType<SetRoundTraceAndSummary>()).SummaryJson).EnumerateArray().Select(p => (int)p.GetProperty("composed").GetDecimal())];

    [Fact]
    public void Everyone_goes_to_0_this_round_and_for_the_day()
    {
        Crash();
        var (_, d) = Advance(_table.Snapshot([9, 8, 7], [5, -4, 0]));

        Assert.Equal([0, 0, 0], Composed(d));
        Assert.Equal(new Dictionary<string, int> { ["p-a"] = -5, ["p-b"] = 4 }, Lasting(d));
    }

    [Fact]
    public void Someone_in_the_room_but_not_the_round_goes_to_0_too()
    {
        Crash();
        var s = _table.Snapshot([9, 8], [5, 0]);
        var (_, d) = Advance(s with { RoomPlayers = [.. s.RoomPlayers, new RoomPlayerRow(Room, "p-z", 3)] });
        Assert.Equal(-3, Lasting(d)["p-z"]);
    }

    [Fact]
    public void Cancelling_it_leaves_every_modifier_as_it_was()
    {
        var crash = Crash();
        _table.Play("Tannin Tantrum", "p-b", "contested_negate", inputs: """{"dc_d20": 15, "dc": 10}""", answering: crash.Id, role: "CARD");
        var (_, d) = Advance(_table.Snapshot([9, 8, 7], [5, -4, 0]));

        Assert.Equal([5, -4, 0], Composed(d));
        Assert.Empty(Lasting(d));
    }

    [Theory]
    [InlineData(true, 5)]
    [InlineData(false, 0)] // Played too late to help.
    public void Bag_for_Life_and_Eternal_Steep_protect_against_it_when_played_first(bool wardFirst, int expected)
    {
        void Ward() => _table.Play("Bag for Life", "p-a", "ward", ModifierWard, "p-a", lasting: true, reaction: false);
        if (wardFirst) Ward();
        Crash();
        if (!wardFirst) Ward();
        var (_, d) = Advance(_table.Snapshot([9, 8, 7], [5, -4, 0]));

        Assert.Equal([expected, 0, 0], Composed(d));
        Assert.Equal(!wardFirst, Lasting(d).ContainsKey("p-a"));
    }

    [Fact]
    public void It_wipes_a_bonus_played_before_it_and_not_one_played_after()
    {
        _table.Modify("p-b", 3);
        Crash();
        _table.Modify("p-c", 5);
        Assert.Equal([0, 0, 5], Composed(Advance(_table.Snapshot([9, 8, 7], [5, 0, 1])).Decision));
    }

    [Fact]
    public void Bitter_Leechs_point_for_the_round_is_wiped_with_the_rest()
    {
        _table.Play("Bitter Leech", "p-b", "persistent_modifier_transfer", """{"per_round_delta": 1}""", "p-a", duration: 3, lasting: true, reaction: false);
        Crash();
        var (_, d) = Advance(_table.Snapshot([9, 8, 7], [5, 0, 0]));

        Assert.Equal([0, 0, 0], Composed(d));
        Assert.Equal(new Dictionary<string, int> { ["p-a"] = -5, ["p-b"] = 0 }, Lasting(d)); // Leech -1 then -4, and +1 then -1.
    }

    [Fact]
    public void Only_the_rest_of_day_part_is_taken_off_for_the_day()
    {
        _table.Modify("p-a", 3);
        Crash();
        _table.Play("Wild Brew Surge", "p-a", "persistent_modifier_transfer", """{"delta": 3}""", "p-a", role: "CASTER", reaction: false);
        var (_, d) = Advance(_table.Snapshot([9, 8, 7], [5, 0, 0]));
        Assert.Equal([3, 0, 0], Composed(d));
        Assert.Equal(-5, Lasting(d)["p-a"]);
    }

    [Fact]
    public void Protection_covers_the_day_even_when_the_round_is_already_at_0()
    {
        _table.Play("Milky Brew", "p-a", "set_modifier", """{"value": 0}""", "p-a", role: "CASTER", reaction: false);
        _table.Play("Eternal Steep", "p-a", "ward", ModifierWard, "p-a", lasting: true, reaction: false);
        Crash();
        Assert.Equal(["p-b"], Lasting(Advance(_table.Snapshot([9, 8, 7], [5, 2, 0])).Decision).Keys);
    }
}
