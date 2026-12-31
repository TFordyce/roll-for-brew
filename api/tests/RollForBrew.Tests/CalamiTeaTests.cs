using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;
using static RollForBrew.Tests.RolloffRound;

namespace RollForBrew.Tests;

/// <summary>Calami-Tea (#724): each target subtracts a d4 from the die they end up with, unless the card was cancelled.</summary>
public class CalamiTeaTests
{
    private const string Tick = """{"die": 4, "sign": -1}""";

    private readonly CardTable _table = new();

    private SpellCastRow Calami(params string[] targets)
    {
        var first = _table.Play("Calami-Tea", "p-a", "per_round_dice_tick", Tick, targets[0], duration: 3, lasting: true, reaction: false);
        foreach (var t in targets.Skip(1))
            _table.Play("Calami-Tea", "p-a", "per_round_dice_tick", Tick, t, on: first, duration: 3, lasting: true, reaction: false);
        return first;
    }

    private SpellCastRow Cancel(SpellCastRow cast, string caster = "p-b") =>
        _table.Play("Tannin Tantrum", caster, "contested_negate", inputs: """{"dc_d20": 15, "dc": 5}""", answering: cast.Id, role: "CARD");

    private static List<int> Dice(Decision<AdvanceOutcome> d) =>
        [.. Json(Assert.Single(d.Writes.OfType<SetRoundTraceAndSummary>()).SummaryJson).EnumerateArray().Select(p => p.GetProperty("roll").GetInt32())];

    [Theory]
    [InlineData("roll_pair_transform", """{"op": "swap"}""", """{"pair": ["p-b", "p-c"]}""", new[] { 9, 14, 6 })] // 17 - 3
    [InlineData("roll_swap", "{}", "{}", new[] { 9, 14, 6 })]
    [InlineData("roll_flip", "{}", "{}", new[] { 12, 12, 4 })] // 21 - 6 - 3
    public void The_d4_comes_off_the_die_they_end_up_with(string kind, string effect, string inputs, int[] expected)
    {
        Calami("p-b");
        _table.Play("A dice card", "p-b", kind, effect, kind == "roll_pair_transform" ? "p-c" : null, inputs);
        Assert.Equal(expected, Dice(Advance(_table.Snapshot([9, 6, 17]), new ScriptedDieRoller(3)).Decision));
    }

    [Fact]
    public void Cancelling_it_saves_everyone_it_was_played_on()
    {
        Cancel(Calami("p-b", "p-c"));
        Assert.Equal([9, 6, 17], Dice(Advance(_table.Snapshot([9, 6, 17])).Decision)); // Throws if a d4 is rolled.
    }

    [Fact]
    public void A_cancelled_cancel_leaves_it_on_everyone()
    {
        var calami = Calami("p-b", "p-c");
        Cancel(Cancel(calami), "p-a");
        var s = _table.Snapshot([9, 6, 17]);
        // Tannin Tantrum marks the row it names as soon as it's played.
        s = s with { SpellCasts = [.. s.SpellCasts.Select(c => c.Id == calami.Id ? c with { Negated = true } : c)] };
        Assert.Equal([9, 5, 15], Dice(Advance(s, new ScriptedDieRoller(1, 2)).Decision));
    }

    [Fact]
    public void Cancelling_a_reroll_for_everyone_stops_every_reroll()
    {
        var first = _table.Play("Tea-M Reroll", "p-a", "forced_reroll", target: "p-a", role: "TABLE");
        foreach (var p in new[] { "p-b", "p-c" }) _table.Play("Tea-M Reroll", "p-a", "forced_reroll", target: p, on: first, role: "TABLE");
        Cancel(first);
        var (s, d) = Advance(_table.Snapshot([9, 6, 17]));
        Assert.Equal([9, 6, 17], Dice(d));
        Assert.All(s.SpellCasts.Where(c => c.EffectKind == "forced_reroll"), c => Assert.True(c.Negated));
    }

    [Fact]
    public void A_cast_negated_for_another_reason_stays_negated_when_there_are_counters()
    {
        var other = _table.Play("Milk First?", "p-a", "forced_reroll", target: "p-c");
        Cancel(Calami("p-b"));
        var s = _table.Snapshot([9, 6, 17]);
        s = s with { SpellCasts = [.. s.SpellCasts.Select(c => c.Id == other.Id ? c with { Negated = true } : c)] };
        Assert.Equal([9, 6, 17], Dice(Advance(s).Decision));
    }
}
