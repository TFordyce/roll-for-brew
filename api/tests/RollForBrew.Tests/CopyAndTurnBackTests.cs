using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;
using static RollForBrew.Tests.RolloffRound;

namespace RollForBrew.Tests;

/// <summary>Mug Mirror, Brew-merang, Saucerer's Apprentice and Saving Steep's nat 1 on every kind of card (#722).
/// p-a plays the card, and p-b answers it.</summary>
public class CopyAndTurnBackTests
{
    private readonly CardTable _table = new();

    private SpellCastRow Mirror(SpellCastRow cast, string by = "p-b") => _table.Play("Mug Mirror", by, "redirect", answering: cast.Id, role: "CARD");

    private SpellCastRow Seize(SpellCastRow cast) =>
        _table.Play("Brew-merang", "p-b", null, inputs: $$"""{"seized_cast_id": "{{cast.Id}}"}""", answering: cast.Id, role: "CARD");

    private SpellCastRow Copy(SpellCastRow cast, string byCast = "") => _table.Play("Saucerer's Apprentice", "p-b", null,
        inputs: $$"""{"copied_cast_id": "{{cast.Id}}", "copy_inputs": {"by_cast": { {{byCast}} } } }""", answering: cast.Id, role: "CARD");

    private SpellCastRow Answer(string how, SpellCastRow cast) => how == "mirror" ? Mirror(cast) : Seize(cast);

    private SpellCastRow Camomile(string target, int rolled) => _table.Play("Sleeping Camomile", "p-a", "fixed_roll", """{"value": 1}""", target,
        $$$"""{"roll_transform": {"kind": "fixed_roll", "order": 0, "players": [{"player_id": "{{{target}}}", "before": {{{rolled}}}, "after": 1}]}}""", reaction: false);

    private SpellCastRow Spoon(string target, int first, int second) => _table.Play("Slipped Spoon", "p-a", "disadvantage", target: target,
        inputs: $$$"""{"roll_transform": {"kind": "disadvantage", "order": 1, "cancelled": false, "dice": [{{{first}}}, {{{second}}}], "players": [{"player_id": "{{{target}}}", "before": {{{first}}}, "after": {{{Math.Min(first, second)}}}}]}}""", reaction: false);

    private SpellCastRow Lasting(string card, string kind, string effect, string target, int duration = 3, SpellCastRow? on = null) =>
        _table.Play(card, "p-a", kind, effect, target, duration: duration, lasting: true, reaction: false, on: on);

    private static List<(int Roll, int Modifier)> Players(Decision<AdvanceOutcome> d) =>
        [.. Json(Assert.Single(d.Writes.OfType<SetRoundTraceAndSummary>()).SummaryJson).EnumerateArray()
            .Select(p => (p.GetProperty("roll").GetInt32(), (int)p.GetProperty("composed").GetDecimal()))];

    private static List<int> Dice(Decision<AdvanceOutcome> d) => [.. Players(d).Select(p => p.Roll)];

    private static List<int> Modifiers(Decision<AdvanceOutcome> d) => [.. Players(d).Select(p => p.Modifier)];

    // ---- Turned back on its caster

    [Theory]
    [InlineData("mirror")]
    [InlineData("seize")]
    public void Sleeping_Camomile_puts_its_caster_to_sleep_and_gives_the_target_their_roll_back(string how)
    {
        Answer(how, Camomile("p-b", 14));
        var (s, d) = Advance(_table.Snapshot([12, 1, 9]));

        Assert.Equal([1, 14, 9], Dice(d));
        Assert.Equal((1, 14), (LayerZero(s, "p-a"), LayerZero(s, "p-b")));
        Assert.Equal("p-a", d.Result.BrewerId);
    }

    [Theory]
    [InlineData("mirror")]
    [InlineData("seize")]
    public void Slipped_Spoon_makes_its_caster_roll_the_second_die(string how)
    {
        Answer(how, Spoon("p-b", 15, 4));
        var (s, d) = Advance(_table.Snapshot([12, 4, 9]), new ScriptedDieRoller(7));

        Assert.Equal([7, 15, 9], Dice(d));
        Assert.Null(s.Rolls.Single(r => r.PlayerId == "p-b").DiscardedValue);
        Assert.Equal(12, s.Rolls.Single(r => r.PlayerId == "p-a").DiscardedValue);
    }

    [Theory]
    [InlineData("mirror")]
    [InlineData("seize")]
    public void Milk_First_makes_its_caster_reroll(string how)
    {
        Answer(how, _table.Play("Milk First?", "p-a", "forced_reroll", target: "p-b"));
        Assert.Equal([3, 6, 9], Dice(Advance(_table.Snapshot([12, 6, 9]), new ScriptedDieRoller(3)).Decision));
    }

    [Theory]
    [InlineData("mirror")]
    [InlineData("seize")]
    public void A_lasting_card_moves_to_its_caster_for_good(string how)
    {
        Answer(how, Lasting("Calami-Tea", "per_round_dice_tick", """{"die": 4, "sign": -1}""", "p-b"));
        Answer(how, Lasting("Caffeine Crash", "set_modifier", """{"value": -1}""", "p-b", duration: 2));
        var (s, d) = Advance(_table.Snapshot([12, 6, 9], [5, 5, 5]), new ScriptedDieRoller(3));

        Assert.Equal([(9, -1), (6, 5), (9, 5)], Players(d));
        Assert.All(s.ActiveEffects, e => Assert.Equal("p-a", e.TargetPlayerId));
    }

    [Fact]
    public void A_card_on_several_players_only_leaves_whoever_turned_it_back()
    {
        var calami = Lasting("Calami-Tea", "per_round_dice_tick", """{"die": 4, "sign": -1}""", "p-c");
        Lasting("Calami-Tea", "per_round_dice_tick", """{"die": 4, "sign": -1}""", "p-b", on: calami);
        Mirror(calami); // Names p-c's row. p-b still only saves themselves.
        Assert.Equal([10, 6, 8], Dice(Advance(_table.Snapshot([12, 6, 9]), new ScriptedDieRoller(1, 2)).Decision));
    }

    [Fact]
    public void Scalding_Pour_turned_back_hits_its_caster_instead_of_whoever_turned_it_back()
    {
        var pour = ScaldingPour();
        Mirror(pour);
        Assert.Equal([-3, 0, -3, -3], Modifiers(Advance(_table.Snapshot([12, 6, 9, 10])).Decision));
    }

    [Theory]
    [InlineData("mirror")]
    [InlineData("seize")]
    public void A_swap_turned_back_does_nothing(string how)
    {
        var swap = _table.Play("Chai-nge of Heart", "p-a", "persistent_modifier_transfer", """{"delta": 5}""", "p-a", reaction: false);
        _table.Play("Chai-nge of Heart", "p-a", "persistent_modifier_transfer", """{"delta": -5}""", "p-b", on: swap, source: swap.Id, reaction: false);
        Answer(how, swap);
        Answer(how, _table.Play("Brew-tal Swap", "p-a", "roll_pair_transform", """{"op": "swap"}""", "p-b", """{"pair": ["p-a", "p-b"]}"""));
        var (s, d) = Advance(_table.Snapshot([12, 6, 9], [0, 5, 0]));

        Assert.Equal([(12, 0), (6, 5), (9, 0)], Players(d));
        Assert.All(s.SpellCasts.Where(c => c.EffectKind == "persistent_modifier_transfer"), c => Assert.True(c.Negated));
    }

    [Fact]
    public void Stir_the_Pot_turned_back_swaps_its_caster_in()
    {
        Mirror(_table.Play("Stir the Pot", "p-a", "roll_pair_transform", """{"op": "swap"}""", inputs: """{"pair": ["p-b", "p-c"]}""", role: "TABLE"));
        Assert.Equal([9, 6, 12], Dice(Advance(_table.Snapshot([12, 6, 9])).Decision));
    }

    [Fact]
    public void Zariels_Fall_turned_back_leaves_that_die_and_seized_only_flips_its_casters()
    {
        Mirror(_table.Play("Zariel's Fall", "p-a", "roll_flip", role: "TABLE"));
        Assert.Equal([9, 6, 12], Dice(Advance(_table.Snapshot([12, 6, 9])).Decision));

        var other = new CopyAndTurnBackTests();
        other.Seize(other._table.Play("Zariel's Fall", "p-a", "roll_flip", role: "TABLE"));
        Assert.Equal([9, 6, 9], Dice(Advance(other._table.Snapshot([12, 6, 9])).Decision));
    }

    [Fact]
    public void Cancelling_the_Mug_Mirror_leaves_the_card_where_it_was()
    {
        var mirror = Mirror(Camomile("p-b", 14));
        _table.Play("Tannin Tantrum", "p-a", "contested_negate", inputs: """{"dc_d20": 15, "dc": 5}""", answering: mirror.Id, role: "CARD");
        Assert.Equal([12, 1, 9], Dice(Advance(_table.Snapshot([12, 1, 9])).Decision));
    }

    [Fact]
    public void Cancelling_Sleeping_Camomile_gives_the_roll_back_before_any_other_dice_move()
    {
        _table.Play("Tannin Tantrum", "p-b", "contested_negate", inputs: """{"dc_d20": 15, "dc": 5}""", answering: Camomile("p-b", 14).Id, role: "CARD");
        _table.Play("Dunkin Disaster", "p-c", "roll_swap");
        Assert.Equal([12, 9, 14], Dice(Advance(_table.Snapshot([12, 1, 9])).Decision)); // p-b is highest with 14, not lowest with 1.
    }

    [Fact]
    public void Advantage_the_target_also_had_counts_again_once_the_spoon_is_gone()
    {
        const string Both = """{"roll_transform": {"kind": "KIND", "order": 1, "cancelled": true, "dice": [5], "players": [{"player_id": "p-b", "before": 5, "after": 5}]}}""";
        _table.Play("Sugar Rush", "p-b", "advantage", target: "p-b", inputs: Both.Replace("KIND", "advantage"), role: "CASTER", reaction: false);
        Mirror(_table.Play("Slipped Spoon", "p-a", "disadvantage", target: "p-b", inputs: Both.Replace("KIND", "disadvantage"), reaction: false));
        Assert.Equal([2, 18, 9], Dice(Advance(_table.Snapshot([12, 5, 9]), new ScriptedDieRoller(2, 18)).Decision));
    }

    // ---- Copied

    private SpellCastRow ScaldingPour()
    {
        var pour = _table.Play("Scalding Pour", "p-a", "flat_modifier", """{"delta": -3}""", role: "ALL_OTHER_PLAYERS", reaction: false, pending: true);
        SpellCastRow last = pour;
        foreach (var p in new[] { "p-b", "p-c", "p-d" })
            last = _table.Play("Scalding Pour", "p-a", "flat_modifier", """{"delta": -3}""", p, on: pour, role: "ALL_OTHER_PLAYERS", reaction: false);
        return last;
    }

    [Fact]
    public void Copying_a_card_on_everyone_else_lands_on_the_copier_once()
    {
        Copy(ScaldingPour());
        Assert.Equal([0, -6, -3, -3], Modifiers(Advance(_table.Snapshot([12, 6, 9, 10])).Decision));
    }

    [Fact]
    public void A_nat_1_on_Saving_Steep_repeats_it_once_too()
    {
        _table.Play("Saving Steep", "p-b", "contested_negate", """{"dc": 10, "backfire": true}""",
            inputs: """{"dc_d20": 1, "dc": 10, "backfire": {"transforms": [], "dice_rolls": {}}}""", answering: ScaldingPour().Id, role: "CARD");
        Assert.Equal([0, -6, -3, -3], Modifiers(Advance(_table.Snapshot([12, 6, 9, 10])).Decision));
    }

    [Fact]
    public void Copying_The_Last_Cuppa_makes_the_copier_immune_for_the_day()
    {
        Copy(_table.Play("The Last Cuppa", "p-a", "brewer_immunity", """{"mode": "last_cuppa", "persist": true, "override_proof": true}""", "p-a",
            lasting: true, role: "CASTER", reaction: false, tier: "epic"));
        var (s, d) = Advance(_table.Snapshot([12, 2, 9]));

        Assert.Equal("p-c", d.Result.BrewerId);
        Assert.Contains(s.ActiveEffects, e => e.TargetPlayerId == "p-b" && e.EffectKind == "brewer_immunity");
    }

    [Fact]
    public void Copying_Sleeping_Camomile_puts_the_copier_to_sleep()
    {
        var camomile = Camomile("p-c", 9);
        Copy(camomile, $$$""" "{{{camomile.Id}}}": {"roll_transform": {"kind": "fixed_roll", "order": 0, "players": [{"player_id": "p-b", "before": 6, "after": 1}]}} """);
        Assert.Equal([12, 1, 1], Dice(Advance(_table.Snapshot([12, 6, 1])).Decision));
    }

    [Fact]
    public void Copying_Brew_tal_Swap_swaps_the_copier_with_the_same_target_afterwards()
    {
        Copy(_table.Play("Brew-tal Swap", "p-a", "roll_pair_transform", """{"op": "swap"}""", "p-c", """{"pair": ["p-a", "p-c"]}"""));
        Assert.Equal([9, 12, 6], Dice(Advance(_table.Snapshot([12, 6, 9])).Decision));
    }

    [Fact]
    public void Copying_a_swap_played_on_you_swaps_you_with_its_caster_again()
    {
        Copy(_table.Play("Brew-tal Swap", "p-a", "roll_pair_transform", """{"op": "swap"}""", "p-b", """{"pair": ["p-a", "p-b"]}"""));
        Assert.Equal([12, 6, 9], Dice(Advance(_table.Snapshot([12, 6, 9])).Decision));
    }

    [Fact]
    public void Copying_Loose_Leaf_lets_the_copier_roll_off_if_they_are_named()
    {
        Copy(_table.Play("Loose Leaf", "p-a", "named_tea_maker_rolloff", target: "p-a", role: "CASTER"));
        var (_, d) = Advance(_table.Snapshot([12, 2, 9]));
        Assert.Equal(["p-b", "p-c"], d.Result.TiedPlayerIds!.Order());
    }

    [Fact]
    public void Copying_Chai_nge_of_Heart_swaps_the_copier_with_its_target_for_the_day()
    {
        var swap = _table.Play("Chai-nge of Heart", "p-a", "persistent_modifier_transfer", """{"delta": 5}""", "p-a", reaction: false);
        _table.Play("Chai-nge of Heart", "p-a", "persistent_modifier_transfer", """{"delta": -5}""", "p-c", on: swap, source: swap.Id, reaction: false);
        Copy(swap);
        var (_, d) = Advance(_table.Snapshot([12, 6, 9], [0, 2, 5]));

        Assert.Equal([5, 0, 2], Modifiers(d)); // First 5/2/0, then p-b and p-c exchange.
        var copies = d.Writes.OfType<InsertSpellCast>().Select(w => (w.Row.TargetPlayerId, w.Row.EffectParams!.Value.GetProperty("delta").GetInt32()));
        Assert.Equal([("p-b", -2), ("p-c", 2)], copies);
    }

    [Fact]
    public void Copying_Tea_Leaf_steals_what_the_first_one_left()
    {
        var leaf = _table.Play("Tea Leaf", "p-a", "set_modifier", """{"value": 0}""", "p-c", reaction: false);
        _table.Play("Tea Leaf", "p-a", "flat_modifier", """{"delta": 5}""", "p-a", on: leaf, role: "CASTER", reaction: false);
        _table.Modify("p-c", 2);
        Copy(leaf);
        Assert.Equal([5, 2, 0], Modifiers(Advance(_table.Snapshot([12, 6, 9], [0, 0, 5])).Decision));
    }

    [Fact]
    public void Copying_Bitter_Leech_drains_the_same_target_for_the_copier()
    {
        Copy(Lasting("Bitter Leech", "persistent_modifier_transfer", """{"per_round_delta": 1}""", "p-c"));
        Assert.Equal([1, 1, 3], Modifiers(Advance(_table.Snapshot([12, 6, 9], [0, 0, 5])).Decision));
    }

    [Fact]
    public void A_copied_reroll_is_rolled_once_and_a_card_roll_off_does_not_copy_it_twice()
    {
        var milk = _table.Play("Milk First?", "p-a", "forced_reroll", target: "p-c");
        Copy(milk, $$$""" "{{{milk.Id}}}": {"roll_transform": {"kind": "forced_reroll", "order": 2, "players": [{"player_id": "p-b", "before": 6, "after": 17}]}} """);
        _table.Play("Topsy-Tea", "p-a", "tea_maker_override", """{"mode": "highest_roll"}""", reaction: false);
        var (s, d) = Advance(_table.Snapshot([12, 6, 9]), new ScriptedDieRoller(17));
        AssertRollsOff2(d, "p-b", "p-c");
        var copies = s.SpellCasts.Count(c => c.SourceCastId is not null);
        (s, d) = Roll(s, ("p-b", 4), ("p-c", 9));

        Assert.Equal("p-b", d.Result.BrewerId);
        Assert.Equal([12, 17, 17], Dice(d));
        Assert.Equal((1, 1), (copies, s.SpellCasts.Count(c => c.SourceCastId is not null)));
    }

    private static void AssertRollsOff2(Decision<AdvanceOutcome> d, params string[] players)
    {
        Assert.Equal(("tie", true), (d.Result.Outcome, d.Result.Rolloff));
        Assert.Equal(players, d.Result.TiedPlayerIds);
    }

    [Fact]
    public void Copying_Spillage_takes_half_of_what_is_left()
    {
        var spillage = _table.Play("Spillage", "p-a", "flat_modifier", """{"delta": -4}""", "p-c", reaction: false);
        _table.Play("Spillage", "p-a", "flat_modifier", """{"delta": 4}""", "p-a", on: spillage, role: "CASTER", reaction: false);
        Copy(spillage);
        Assert.Equal([4, 2, 2], Modifiers(Advance(_table.Snapshot([12, 6, 9], [0, 0, 8])).Decision));
    }

    [Fact]
    public void Protection_stops_a_copied_swap()
    {
        var swap = _table.Play("Chai-nge of Heart", "p-a", "persistent_modifier_transfer", """{"delta": 5}""", "p-a", reaction: false);
        _table.Play("Chai-nge of Heart", "p-a", "persistent_modifier_transfer", """{"delta": -5}""", "p-c", on: swap, source: swap.Id, reaction: false);
        _table.Play("Bag for Life", "p-b", "ward", """{"domain": ["modifier"], "polarity": ["positive", "negative"]}""", "p-b", lasting: true);
        Copy(swap);
        Assert.Equal([5, 2, 0], Modifiers(Advance(_table.Snapshot([12, 6, 9], [0, 2, 5])).Decision));
    }

    [Fact]
    public void A_copy_takes_its_turn_from_when_it_was_played()
    {
        Copy(_table.Modify("p-a", 3));
        _table.Play("Milky Brew", "p-c", "set_modifier", """{"value": 0}""", "p-b");
        Assert.Equal([3, 0, 0], Modifiers(Advance(_table.Snapshot([12, 6, 9])).Decision));
    }

    [Fact]
    public void One_of_two_spoons_cancelled_keeps_the_dice_already_rolled()
    {
        _table.Play("Tannin Tantrum", "p-b", "contested_negate", inputs: """{"dc_d20": 15, "dc": 5}""", answering: Spoon("p-b", 15, 4).Id, role: "CARD");
        Spoon("p-b", 15, 4);
        var s = _table.Snapshot([12, 4, 9]);
        s = s with { Rolls = [.. s.Rolls.Select(r => r.PlayerId == "p-b" ? r with { DiscardedValue = 15 } : r)] };
        Assert.Equal([12, 4, 9], Dice(Advance(s).Decision));
    }

    [Fact]
    public void A_typed_in_roll_already_counts_the_advantage_it_was_read_out_with()
    {
        _table.Play("Sugar Rush", "p-b", "advantage", target: "p-b", role: "CASTER", reaction: false);
        Mirror(_table.Play("Slipped Spoon", "p-a", "disadvantage", target: "p-b", reaction: false));
        var s = _table.Snapshot([12, 6, 9]);
        s = s with { Rolls = [.. s.Rolls.Select(r => r with { InputMode = "manual" })] };
        Assert.Equal([7, 6, 9], Dice(Advance(s, new ScriptedDieRoller(7)).Decision));
    }
}
