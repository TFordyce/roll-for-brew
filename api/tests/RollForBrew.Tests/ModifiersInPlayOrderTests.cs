using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;
using static RollForBrew.Tests.RolloffRound;

namespace RollForBrew.Tests;

/// <summary>Cards change the modifiers players have when they're played (#725).</summary>
public class ModifiersInPlayOrderTests
{
    private const string Zero = """{"value": 0}""", ByHighestModifier = """{"mode": "highest_modifier", "no_modifier_gain": true}""";
    private const string BagForLife = """{"domain": ["modifier"], "polarity": ["positive", "negative"], "block_copy": true}""";

    private readonly CardTable _table = new();

    private decimal[] Modifiers(int[] rolls, int[]? modifiers = null) =>
        [.. Evaluator.Evaluate(_table.Snapshot(rolls, modifiers), Round, new Domain.Dice.NoDiceRoller()).Players!.Select(p => p.Composed)];

    private void Swap(string a, string b, int aModifier, int bModifier)
    {
        var first = _table.Play("Chai-nge of Heart", a, "persistent_modifier_transfer", $$"""{"delta": {{bModifier - aModifier}}}""", a);
        _table.Play("Chai-nge of Heart", a, "persistent_modifier_transfer", $$"""{"delta": {{aModifier - bModifier}}}""", b, on: first, source: first.Id);
    }

    [Fact]
    public void A_set_wipes_what_came_before_it_but_not_what_comes_after()
    {
        _table.Modify("p-a", 3);
        _table.Play("Milky Brew", "p-b", "set_modifier", Zero, "p-a");
        Assert.Equal([0, 0], Modifiers([5, 9], [2, 0]));

        _table.Play("Six Sugars", "p-a", "dice_modifier", """{"dice": "1d6"}""", "p-a", """{"dice_roll": 6}""");
        Assert.Equal([6, 0], Modifiers([5, 9], [2, 0]));
    }

    [Fact]
    public void Double_Shot_doubles_what_the_player_has_by_then()
    {
        _table.Modify("p-a", 3);
        _table.Play("Double Shot", "p-a", "modifier_multiplier", """{"multiplier": 2}""", "p-a");
        _table.Modify("p-a", 1);
        Assert.Equal([11, 0], Modifiers([5, 9], [2, 0]));
    }

    [Fact]
    public void Boil_Over_counts_from_when_it_was_played_though_its_rows_come_when_the_round_closes()
    {
        var boil = _table.Play("Boil Over", "p-a", "set_modifier", Zero, role: "TABLE", reaction: false, pending: true);
        _table.Modify("p-b", 3);
        foreach (var p in new[] { "p-a", "p-b" })
            _table.Play("Boil Over", "p-a", "set_modifier", Zero, p, on: boil, role: "TABLE", reaction: false);
        Assert.Equal([0, 3], Modifiers([5, 9], [2, 4]));
    }

    [Fact]
    public void Boil_Over_counts_for_everyone_before_the_round_closes()
    {
        _table.Play("Boil Over", "p-a", "set_modifier", Zero, role: "TABLE", reaction: false, pending: true);
        _table.Modify("p-b", 3);
        var now = RoundModifiers.Now(_table.Snapshot([5, 9], [2, 4]), Round);
        Assert.Equal([0, 3], new[] { now["p-a"], now["p-b"] });
    }

    [Theory]
    [InlineData(true, 3)] // Wiped before the bonus.
    [InlineData(false, -1)]
    public void Caffeine_Crash_played_this_round_takes_its_turn_like_any_other_card(bool crashFirst, int expected)
    {
        void Crash() => _table.Play("Caffeine Crash", "p-b", "set_modifier", """{"value": -1}""", "p-a", duration: 2, lasting: true, reaction: false);
        if (crashFirst) Crash();
        _table.Modify("p-a", 4);
        if (!crashFirst) Crash();
        Assert.Equal([expected, 0], Modifiers([5, 9], [2, 0]));
    }

    [Fact]
    public void A_swap_counts_this_round_and_exchanges_what_both_have_by_then()
    {
        Swap("p-a", "p-b", 0, 5);
        Assert.Equal([5, 0], Modifiers([5, 9], [0, 5]));

        _table.Modify("p-a", 3);
        Assert.Equal([8, 0], Modifiers([5, 9], [0, 5]));
    }

    [Fact]
    public void A_swap_after_Boil_Over_exchanges_nothing_this_round_but_still_lasts()
    {
        foreach (var p in new[] { "p-a", "p-b" }) _table.Play("Boil Over", "p-a", "set_modifier", Zero, p, role: "TABLE");
        Swap("p-a", "p-b", 0, 5);
        var s = _table.Snapshot([5, 9], [0, 5]);
        var r = Evaluator.Evaluate(s, Round, new Domain.Dice.NoDiceRoller());

        Assert.Equal([0, 0], r.Players!.Select(p => p.Composed));
        Assert.Equal([5m, -5m], r.Trace.Where(t => t.Extras.ContainsKey("rest_of_day")).Select(t => (decimal)t.Extras["delta"]!));
    }

    [Theory]
    [InlineData(true, new[] { 1, -1 })]
    [InlineData(false, new[] { 0, 0 })]
    public void Bitter_Leech_counts_in_the_round_it_is_played_from_when_it_is_played(bool wipedFirst, int[] expected)
    {
        void Wipe() { foreach (var p in new[] { "p-a", "p-b" }) _table.Play("Boil Over", "p-a", "set_modifier", Zero, p, role: "TABLE"); }
        if (wipedFirst) Wipe();
        _table.Play("Bitter Leech", "p-a", "persistent_modifier_transfer", """{"per_round_delta": 1}""", "p-b", duration: 3, lasting: true, reaction: false);
        if (!wipedFirst) Wipe();
        Assert.Equal(expected.Select(e => (decimal)e), Modifiers([5, 9], [2, 4]));
    }

    [Fact]
    public void A_Bitter_Leech_caster_with_Bag_for_Life_drains_the_target_but_gains_nothing()
    {
        _table.Play("Bag for Life", "p-a", "ward", BagForLife, "p-a", lasting: true, reaction: false);
        _table.Play("Bitter Leech", "p-a", "persistent_modifier_transfer", """{"per_round_delta": 1}""", "p-b", duration: 3, lasting: true, reaction: false);
        Assert.Equal([2, 3], Modifiers([5, 9], [2, 4]));
    }

    [Theory]
    [InlineData(true, "p-a")] // p-b was on 0 when Drip Tray was played.
    [InlineData(false, "p-b")] // Still on 6 then.
    public void Drip_Tray_goes_by_the_modifiers_players_have_when_it_is_played(bool milkyFirst, string brewer)
    {
        void Milky() => _table.Play("Milky Brew", "p-a", "set_modifier", Zero, "p-b");
        if (milkyFirst) Milky();
        _table.Play("Drip Tray", "p-c", "tea_maker_override", ByHighestModifier);
        if (!milkyFirst) Milky();

        var (_, d) = Advance(_table.Snapshot([15, 16, 2], [3, 6, 0]));

        Assert.Equal(brewer, d.Result.BrewerId);
    }

    [Fact]
    public void Protection_only_covers_what_comes_after_it()
    {
        _table.Play("Milky Brew", "p-b", "set_modifier", Zero, "p-a");
        _table.Play("Bag for Life", "p-a", "ward", BagForLife, "p-a", lasting: true, reaction: false);
        _table.Modify("p-a", 3);
        Assert.Equal([0, 0], Modifiers([5, 9], [2, 0]));
    }
}
