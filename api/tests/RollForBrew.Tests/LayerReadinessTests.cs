using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests;

/// <summary>Seam 1 for #465: one function answers "where is this Layer?". The noop reasons
/// themselves are pinned against SQL by <see cref="AdvanceRoundScenarioTests"/>; these pin the
/// shape nothing in SQL returns: who each hold waits on.</summary>
public class LayerReadinessTests
{
    private static readonly Guid Room = Guid.NewGuid();
    private static readonly Guid Round = Guid.NewGuid();
    private static readonly Guid Card = Guid.NewGuid();
    private static readonly Guid Instance = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);

    private static RoundSnapshot Snapshot(int[] rolls, params SpellCastRow[] casts)
    {
        string[] players = ["p-a", "p-b"];
        return new RoundSnapshot(
            Room, Now, [new RoomRow(Room, false)],
            [new RoundRow(Round, Room, "p-a", "closed", Now, null, Now, null, null, 0, 0, 0, [], null, null, null)],
            [.. players.Select(p => new RoundParticipantRow(Round, p, Now, null))],
            [],
            [.. rolls.Select((v, i) => new RollRow(Round, players[i], 0, v, "in_app", 0, Now, null, false, 0))],
            casts, [],
            [new DeckInstanceRow(Instance, Card, "in_deck", null)],
            [new SpellCardRow(Card, "A Card", "A", "OPPONENT", "common", "", null, null)],
            [], [], []);
    }

    private static SpellCastRow Cast(
        string kind, string? target = null, bool pending = false, string? effectParams = null, string? inputs = null,
        string? targetRole = null, Guid? reactionWindowId = null) =>
        new(Guid.NewGuid(), Round, "p-b", Instance, target, pending, kind,
            effectParams is null ? null : JsonDocument.Parse(effectParams).RootElement, null, Now, reactionWindowId, false, 1, targetRole,
            inputs is null ? null : JsonDocument.Parse(inputs).RootElement, null, null, null, 0, null);

    [Fact]
    public void A_fully_rolled_layer_with_no_holds_is_complete()
    {
        var state = LayerReadiness.Of(Snapshot([3, 9]), Round, 0);
        Assert.True(state.IsComplete);
        Assert.Equal(["p-a", "p-b"], state.ExpectedRollerIds);
        Assert.Equal(["p-a", "p-b"], state.RolledIds);
        Assert.Empty(state.Holds);
    }

    [Fact]
    public void A_missing_roll_is_not_a_hold_but_the_layer_is_incomplete()
    {
        var state = LayerReadiness.Of(Snapshot([3]), Round, 0);
        Assert.False(state.IsComplete);
        Assert.Empty(state.Holds);
        Assert.Equal("layer_incomplete", state.HoldReason);
    }

    [Fact]
    public void A_pending_die_waits_on_its_caster()
    {
        var hold = Assert.Single(LayerReadiness.Of(Snapshot([3, 9], Cast("dice_modifier", "p-a")), Round, 0).Holds);
        Assert.Equal(LayerHoldKind.PendingDie, hold.Kind);
        Assert.Equal(["p-b"], hold.WaitingOn);
    }

    [Fact]
    public void A_deferred_target_waits_on_its_caster()
    {
        var hold = Assert.Single(LayerReadiness.Of(Snapshot([3, 9], Cast("forced_reroll", pending: true)), Round, 0).Holds);
        Assert.Equal(LayerHoldKind.DeferredTarget, hold.Kind);
        Assert.Equal(["p-b"], hold.WaitingOn);
    }

    [Fact]
    public void A_revolt_pick_holds_nothing_until_the_dice_are_final_then_waits_on_the_picker()
    {
        const string Revolt = """{"mode": "chosen", "picker": "lowest_roller"}""";
        Assert.True(LayerReadiness.Of(Snapshot([3, 9], Cast("tea_maker_override", effectParams: Revolt)), Round, 0).IsComplete);

        var final = Cast("tea_maker_override", effectParams: Revolt, inputs: """{"revolt_picker": "p-a", "revolt_pick_since": "2026-01-01T09:00:00Z"}""");
        var state = LayerReadiness.Of(Snapshot([3, 9], final), Round, 0);
        Assert.Equal(["p-a"], Assert.Single(state.Holds).WaitingOn);
        Assert.Equal("revolt_pick_pending", state.HoldReason);
    }

    [Fact]
    public void An_owed_compelled_action_stops_rolling_but_the_players_stay_expected()
    {
        var compel = Cast("compel_cast", inputs: $$"""{"compelled": [{"player_id": "p-a", "card_instance_id": "{{Guid.NewGuid()}}", "casting_time": "A"}]}""");

        var state = LayerReadiness.Of(Snapshot([], compel), Round, 0);

        Assert.Equal(["p-a"], Assert.Single(state.Holds).WaitingOn);
        Assert.Contains("p-b", state.ExpectedRollerIds);
        Assert.False(state.MayRoll("p-b"));
    }

    [Fact]
    public void An_owed_compelled_reaction_holds_nothing_at_rolling_time()
    {
        var compel = Cast("compel_cast", inputs: $$"""{"compelled": [{"player_id": "p-a", "card_instance_id": "{{Guid.NewGuid()}}", "casting_time": "R"}]}""");
        var state = LayerReadiness.Of(Snapshot([], compel), Round, 0);
        Assert.Empty(state.Holds);
        Assert.True(state.MayRoll("p-a"));
    }

    [Fact]
    public void A_roll_exempt_caster_is_not_expected()
    {
        var exempt = Cast("flat_modifier", "p-b", effectParams: """{"exempt_from_rolling": true}""");
        var one = LayerReadiness.Of(Snapshot([3], exempt), Round, 0);
        Assert.Equal(["p-a"], one.ExpectedRollerIds);
        Assert.True(one.IsComplete);
    }

    [Fact]
    public void Wild_brew_surge_table_forced_reroll_placeholder_does_not_hold_layer_0()
    {
        // #683: Wild Brew Surge branch 4 inserts a TABLE forced_reroll placeholder with
        // TargetPending = true; FanOut adds per-participant rows and leaves the placeholder behind.
        var placeholder = Cast("forced_reroll", target: null, pending: true, effectParams: "{}", targetRole: "TABLE");
        var fanA = Cast("forced_reroll", target: "p-a", pending: false, effectParams: "{}", targetRole: "TABLE");
        var fanB = Cast("forced_reroll", target: "p-b", pending: false, effectParams: "{}", targetRole: "TABLE");

        var state = LayerReadiness.Of(Snapshot([3, 9], placeholder, fanA, fanB), Round, 0);

        Assert.Empty(state.Holds);
        Assert.True(state.IsComplete);
    }

    [Fact]
    public void All_other_players_forced_reroll_placeholder_does_not_hold_layer_0()
    {
        var placeholder = Cast("forced_reroll", target: null, pending: true, effectParams: "{}", targetRole: "ALL_OTHER_PLAYERS");
        var fanA = Cast("forced_reroll", target: "p-a", pending: false, effectParams: "{}", targetRole: "ALL_OTHER_PLAYERS");

        var state = LayerReadiness.Of(Snapshot([3, 9], placeholder, fanA), Round, 0);

        Assert.Empty(state.Holds);
        Assert.True(state.IsComplete);
    }

    [Theory]
    [InlineData("TABLE")]
    [InlineData("ALL_OTHER_PLAYERS")]
    public void Fan_out_dice_modifier_placeholder_does_not_hold_layer_0(string targetRole)
    {
        // #683: FanOut rolls cast_inputs.dice_roll onto each fanned-out row and leaves the
        // placeholder with TargetPending = true and CastInputs = null.
        var placeholder = Cast("dice_modifier", target: null, pending: true, effectParams: """{"dice": "1d4"}""", targetRole: targetRole);
        SpellCastRow[] casts = targetRole == "TABLE"
            ? [
                placeholder,
                Cast("dice_modifier", target: "p-a", pending: false, effectParams: """{"dice": "1d4"}""", inputs: """{"dice_roll": 2}""", targetRole: targetRole),
                Cast("dice_modifier", target: "p-b", pending: false, effectParams: """{"dice": "1d4"}""", inputs: """{"dice_roll": 4}""", targetRole: targetRole),
            ]
            : [
                placeholder,
                Cast("dice_modifier", target: "p-a", pending: false, effectParams: """{"dice": "1d4"}""", inputs: """{"dice_roll": 2}""", targetRole: targetRole),
            ];

        var state = LayerReadiness.Of(Snapshot([3, 9], casts), Round, 0);

        Assert.Empty(state.Holds);
        Assert.True(state.IsComplete);
    }

    [Theory]
    [InlineData("TARGET")]
    [InlineData(null)]
    public void A_genuine_deferred_forced_reroll_still_holds_layer_0(string? targetRole)
    {
        // Yorkshire Terror deferred target keeps TargetRole = TARGET (or null) and TargetPending = true.
        var yorkshireTerror = Cast("forced_reroll", target: null, pending: true, targetRole: targetRole);

        var state = LayerReadiness.Of(Snapshot([3, 9], yorkshireTerror), Round, 0);

        var hold = Assert.Single(state.Holds);
        Assert.Equal(LayerHoldKind.DeferredTarget, hold.Kind);
        Assert.Equal(["p-b"], hold.WaitingOn);
        Assert.Equal([yorkshireTerror.Id], hold.Casts);
        Assert.False(state.IsComplete);
    }

    [Theory]
    [InlineData("p-a", false, "TARGET", null, false)]
    [InlineData("p-b", false, "CASTER", """{"courage_token_cast_id": "00000000-0000-0000-0000-000000000001"}""", true)]
    [InlineData(null, true, "TARGET", null, false)]
    [InlineData(null, true, null, null, false)]
    public void A_genuine_pending_die_still_holds_layer_0_until_rolled(
        string? target, bool pending, string? targetRole, string? inputs, bool inReactionWindow)
    {
        // Covers Cold Tea / Slipped Spoon / Six Sugars (targeted), Courage Token spend (CASTER in window),
        // and deferred single-target dice_modifier casts.
        var cast = Cast(
            "dice_modifier", target: target, pending: pending,
            effectParams: """{"dice": "1d6"}""", inputs: inputs, targetRole: targetRole,
            reactionWindowId: inReactionWindow ? Guid.NewGuid() : null);

        var held = LayerReadiness.Of(Snapshot([3, 9], cast), Round, 0);
        var hold = Assert.Single(held.Holds);
        Assert.Equal(LayerHoldKind.PendingDie, hold.Kind);
        Assert.Equal(["p-b"], hold.WaitingOn);
        Assert.Equal([cast.Id], hold.Casts);
        Assert.False(held.IsComplete);

        var rolled = cast with { CastInputs = JsonDocument.Parse("""{"dice_roll": 4}""").RootElement };
        var released = LayerReadiness.Of(Snapshot([3, 9], rolled), Round, 0);
        Assert.Empty(released.Holds);
        Assert.True(released.IsComplete);
    }
}
