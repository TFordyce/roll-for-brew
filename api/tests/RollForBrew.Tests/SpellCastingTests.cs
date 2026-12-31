using RollForBrew.Domain;
using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests;

/// <summary>Seam 1 for #555: what casting, naming a deferred target and dispelling decide,
/// without a database. The same rules run against real Postgres, bridges included, in
/// <see cref="SpellCastingHttpTests"/>.</summary>
public class SpellCastingTests
{
    private static readonly Guid Room = Guid.NewGuid();
    private static readonly Guid Round = Guid.NewGuid();
    private static readonly Guid PrevRound = Guid.NewGuid();
    private static readonly Guid Instance = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);

    private static readonly SpellCardRow Yorkshire = Card("Yorkshire Terror", "OPPONENT", duration: 1);
    private static readonly SpellCardRow MugBond = Card("Steaming Mug Bond", "OPPONENT", tier: "rare");
    private static readonly SpellCardRow StirThePot = Card("Stir the Pot", "OPPONENT", tier: "rare");
    private static readonly SpellCardRow TeaLeaf = Card("Tea Leaf", "OPPONENT", tier: "rare");
    private static readonly SpellCardRow BesTea = Card("Bes-Tea", "OPPONENT");
    private static readonly SpellCardRow Spillage = Card("Spillage", "OPPONENT");
    private static readonly SpellCardRow Chainge = Card("Chai-nge of Heart", "OPPONENT", tier: "rare");
    private static readonly SpellCardRow BitterLeech = Card("Bitter Leech", "OPPONENT", tier: "rare", duration: 3);
    private static readonly SpellCardRow TeaHeist = Card("Tea Heist", "OPPONENT", tier: "rare");
    private static readonly SpellCardRow Wild = Card("Wild Brew Surge", "WILD", tier: "epic");
    private static readonly SpellCardRow Genie = Card("Genie in the Teapot", "CARD", tier: "epic");
    private static readonly SpellCardRow Saucer = Card("Inscribed Saucer", "TABLE", tier: "rare");
    private static readonly SpellCardRow Brewmageddon = Card("Brewmageddon", "TABLE", tier: "epic");
    private static readonly SpellCardRow DiceChosen = Card("Chosen Dice", "CHOSEN_PLAYERS", duration: 1);
    private static readonly SpellCardRow TableReroll = Card("Tea-M Reroll", "TABLE");
    private static readonly SpellCardRow ColdTea = Card("Cold Tea", "OPPONENT");
    private static readonly SpellCardRow KettleCrash = Card("Kettle Crash", "TABLE", tier: "rare");
    private static readonly SpellCardRow TickChosen = Card("Chosen Tick", "CHOSEN_PLAYERS", duration: 2);
    private static readonly SpellCardRow Reaction = Card("A Reaction", "OPPONENT", castingTime: "R");
    private static readonly SpellCardRow Detox = Card("Greater Detox", "CARD", tier: "epic");
    private static readonly SpellCardRow Ward = Card("Eternal Steep", "SELF", tier: "rare");
    private static readonly SpellCardRow LastCuppa = Card("The Last Cuppa", "SELF", tier: "epic");
    private static readonly SpellCardRow ScaldingPour = Card("Scalding Pour", "TABLE", tier: "rare");
    private static readonly SpellCardRow KettleStorm = Card("Kettle Storm", "TABLE", tier: "epic");
    private static readonly SpellCardRow BoilOver = Card("Boil Over", "TABLE", tier: "rare");
    private static readonly SpellCardRow BrewersBlessing = Card("Brewer's Blessing", "PLAYER");

    private static readonly SpellCardRow LastDrip = Card("Last Drip", "TABLE");

    private static readonly SpellCardRow[] Cards =
        [Yorkshire, LastDrip, MugBond, StirThePot, TeaLeaf, BesTea, Spillage, Chainge, BitterLeech, TeaHeist, Wild, Genie, Saucer, Brewmageddon, DiceChosen, TableReroll, ColdTea, KettleCrash, TickChosen, Reaction, Detox, Ward, LastCuppa, ScaldingPour, KettleStorm, BoilOver, BrewersBlessing];

    private static readonly SpellCardEffectRow[] Effects =
    [
        Effect(LastDrip, "TABLE", "tea_maker_override", """{"mode": "prev_round_highest", "modifier_gain": 0}"""),
        Effect(Yorkshire, "TARGET", "forced_reroll", "{}"),
        Effect(Wild, "WILD", "wild_dispatch", "{}"),
        Effect(Saucer, "TABLE", "declared_number_tea_maker", "{}"),
        Effect(Brewmageddon, "TABLE", "compel_cast", "{}"),
        Effect(DiceChosen, "CHOSEN_PLAYERS", "dice_modifier", """{"dice": "2d4", "max_targets": 2}"""),
        Effect(TableReroll, "TABLE", "forced_reroll", "{}"),
        Effect(ColdTea, "TARGET", "flat_modifier", """{"delta": -3}"""),
        Effect(ColdTea, "CASTER", "dice_modifier", """{"dice": "1d4"}""", ordinal: 2),
        Effect(KettleCrash, "TABLE", "reset_persistent_modifier", "{}"),
        Effect(TickChosen, "CHOSEN_PLAYERS", "per_round_dice_tick", """{"die": 4, "sign": -1, "max_targets": 1}"""),
        Effect(Detox, "TARGET", "dispel", """{"tiers": ["rare", "epic"]}"""),
        Effect(LastCuppa, "CASTER", "brewer_immunity", """{"mode": "last_cuppa", "persist": true, "undispellable": true}"""),
        Effect(ScaldingPour, "ALL_OTHER_PLAYERS", "flat_modifier", """{"delta": -3}"""),
        Effect(KettleStorm, "ALL_OTHER_PLAYERS", "flat_modifier", """{"delta": -8}"""),
        Effect(BoilOver, "TABLE", "set_modifier", """{"value": 0}"""),
        Effect(BrewersBlessing, "TARGET", "flat_modifier", """{"delta": 5}"""),
    ];

    private static SpellCardRow Card(string name, string target, string castingTime = "A", string tier = "common", int? duration = null) =>
        new(Guid.NewGuid(), name, castingTime, target, tier, "", duration, null);

    private static SpellCardEffectRow Effect(SpellCardRow card, string role, string kind, string ep, int ordinal = 1) =>
        new(Guid.NewGuid(), card.Id, role, kind, JsonDocument.Parse(ep).RootElement, ordinal);

    private static HeldCard Holding(SpellCardRow card) => new(Instance, card.Id);

    private static RoundSnapshot Snapshot(
        string status = "open", IEnumerable<SpellCastRow>? casts = null, IEnumerable<ActiveEffectRow>? effects = null,
        IEnumerable<DeckInstanceRow>? deck = null, IEnumerable<ReactionWindowRow>? windows = null,
        (int A, int B, int C) modifiers = default)
    {
        string[] players = ["p-a", "p-b", "p-c"];
        return new RoundSnapshot(
            Room, Now, [new RoomRow(Room, false)],
            [
                new RoundRow(PrevRound, Room, "p-a", "resolved", Now.AddHours(-2), Now.AddHours(-1), Now.AddHours(-2), "p-a", 1, 0, 0, 0, [], null, null, null),
                new RoundRow(Round, Room, "p-a", status, Now, null, Now, null, null, 0, 0, 0, [], null, null, null),
            ],
            [.. players.Select(p => new RoundParticipantRow(Round, p, Now, null)), .. players.Select(p => new RoundParticipantRow(PrevRound, p, Now, null))],
            [], [],
            [.. casts ?? []], [.. effects ?? []],
            [new DeckInstanceRow(Instance, Yorkshire.Id, "held", "p-a"), .. deck ?? []],
            Cards, Effects,
            [new RoomPlayerRow(Room, "p-a", modifiers.A), new RoomPlayerRow(Room, "p-b", modifiers.B), new RoomPlayerRow(Room, "p-c", modifiers.C)],
            [], [.. windows ?? []]);
    }

    private static Decision<Guid?> Cast(RoundSnapshot s, SpellCardRow card, CastRequest? req = null, IDieRoller? dice = null,
        IReadOnlySet<Guid>? inDeck = null, string player = "p-a") =>
        SpellCasting.Cast(
            inDeck is null ? s : s with { InDeckCardIds = [.. inDeck] },
            Round, player, Holding(card), req ?? new CastRequest(), dice ?? new NoDiceRoller());

    private static List<SpellCastRow> Rows(Decision<Guid?> d) => [.. d.Writes.OfType<InsertSpellCast>().Select(w => w.Row)];

    /// <summary>What record_active_effect_if_persistent's port recorded (#672).</summary>
    private static List<InsertActiveEffect> Recorded(Decision<Guid?> d) => [.. d.Writes.OfType<InsertActiveEffect>()];

    private static string Code(Action act) => Assert.Throws<RefusalException>(act).Code;

    private static JsonElement? J(string json) => JsonDocument.Parse(json).RootElement;

    /// <summary>A live ward on <paramref name="target"/>, cast in the previous round.</summary>
    private static (SpellCastRow Cast, ActiveEffectRow Effect) WardOn(string target, string ep)
    {
        var cast = new SpellCastRow(Guid.NewGuid(), PrevRound, target, Guid.NewGuid(), target, false, "ward", J(ep), null, Now.AddHours(-2),
            null, false, 1, "CASTER", null, null, null, null, 0, null);
        var effect = new ActiveEffectRow(Guid.NewGuid(), Room, target, target, cast.Id, Ward.Id, "ward", J(ep)!.Value, null, Now.AddHours(-2), false, null);
        return (cast, effect);
    }

    // ---- cast_spell_card: entry checks

    [Fact]
    public void An_opponent_card_with_a_target_spends_the_card_and_emits_one_target_row()
    {
        var d = Cast(Snapshot(), Yorkshire, new CastRequest("p-b"));

        Assert.Equal(new ReturnCardToDeck(Instance), d.Writes[0]);
        var row = Assert.Single(Rows(d));
        Assert.Equal(("p-b", false, "forced_reroll", "TARGET", "p-a", Instance), (row.TargetPlayerId, row.TargetPending, row.EffectKind, row.TargetRole, row.CasterId, row.CardInstanceId));
        Assert.Equal(row.Id, d.Result);
        var persist = Assert.Single(Recorded(d));
        Assert.Equal((Room, "p-a", "p-b", Yorkshire.Id, "forced_reroll", row.Id, (int?)1, false),
            (persist.RoomId, persist.CasterId, persist.TargetPlayerId, persist.CardId, persist.EffectKind, persist.SourceCastId, persist.RoundsRemaining, persist.IsUndispellable));
        // Nobody compelled it, so _rr_finish_compelled_cast's port adds nothing.
        Assert.DoesNotContain(d.Writes, w => w is MergeCastInputs);
        Assert.Equal("room-changed", Assert.Single(d.Events).Name);
    }

    [Fact]
    public void An_opponent_card_with_no_target_defers_it_and_records_no_effect_yet()
    {
        var row = Assert.Single(Rows(Cast(Snapshot(), Yorkshire)));
        Assert.Null(row.TargetPlayerId);
        Assert.True(row.TargetPending);
        Assert.Empty(Recorded(Cast(Snapshot(), Yorkshire)));
    }

    [Fact]
    public void The_entry_checks_refuse_with_their_codes()
    {
        Assert.Equal("round_not_found", Code(() => SpellCasting.Cast(null, Round, "p-a", Holding(Yorkshire), new CastRequest(), new NoDiceRoller())));
        Assert.Equal("round_not_open_for_casting", Code(() => Cast(Snapshot("closed"), Yorkshire, new CastRequest("p-b"))));
        Assert.Equal("not_round_participant", Code(() => Cast(Snapshot(), Yorkshire, new CastRequest("p-b"), player: "p-z")));
        Assert.Equal("no_held_card", Code(() => SpellCasting.Cast(Snapshot(), Round, "p-a", null, new CastRequest(), new NoDiceRoller())));
        Assert.Equal("not_an_action_card", Code(() => Cast(Snapshot(), Reaction)));
        Assert.Equal("invalid_cast_target", Code(() => Cast(Snapshot(), Yorkshire, new CastRequest("p-a"))));
        Assert.Equal("invalid_cast_target", Code(() => Cast(Snapshot(), Yorkshire, new CastRequest("p-z"))));
        Assert.Equal("invalid_cast_target", Code(() => Cast(Snapshot(), LastCuppa, new CastRequest("p-b"))));
        Assert.Equal("invalid_cast_target", Code(() => Cast(Snapshot(), DiceChosen)));
        Assert.Equal("invalid_cast_target", Code(() => Cast(Snapshot(), DiceChosen, new CastRequest(ChosenPlayerIds: ["p-b", "p-b"]))));
        Assert.Equal("target_not_castable_pre_roll", Code(() => Cast(Snapshot(), Detox)));
    }

    [Fact]
    public void A_self_card_targets_the_caster_and_records_its_persistent_effect()
    {
        var d = Cast(Snapshot(), LastCuppa);

        var row = Assert.Single(Rows(d));
        Assert.Equal(("p-a", "CASTER", "brewer_immunity"), (row.TargetPlayerId, row.TargetRole, row.EffectKind));
        // No duration, but persist = true: an unbounded row, undispellable as its params say (#428).
        var persist = Assert.Single(Recorded(d));
        Assert.Equal((null, true), (persist.RoundsRemaining, persist.IsUndispellable));
    }

    // ---- Brewmageddon's Compelled Cast step (#440)

    private static SpellCastRow Compel(string player) =>
        new(Guid.NewGuid(), Round, "p-c", Guid.NewGuid(), null, false, "compel_cast", J("{}"), null, Now, null, false, 1, "TABLE",
            J($$"""{"compelled": [{"player_id": "{{player}}", "card_instance_id": "{{Instance}}", "casting_time": "A"}]}"""),
            null, null, null, 0, null);

    [Fact]
    public void A_player_who_owes_a_compelled_cast_may_cast_while_the_round_is_closed_but_must_name_the_target()
    {
        var compel = Compel("p-a");
        var s = Snapshot("closed", casts: [compel]);

        Assert.Equal("compelled_cast_required", Code(() => Cast(s, Yorkshire)));
        Assert.Equal("compelled_cast_required", Code(() => Cast(s, Wild, dice: new ScriptedDieRoller(1))));
        var d = Cast(s, Yorkshire, new CastRequest("p-b"));
        Assert.Equal("p-b", Assert.Single(Rows(d)).TargetPlayerId);
        AssertFinishesCompelled(d.Writes, compel.Id);
        Assert.Equal("round_not_open_for_casting", Code(() => Cast(s, Yorkshire, new CastRequest("p-a"), player: "p-b")));
    }

    // ---- By-name branches

    [Fact]
    public void Steaming_Mug_Bond_needs_an_explicit_target_and_links_caster_and_target_on_the_lower_die()
    {
        Assert.Equal("invalid_cast_target", Code(() => Cast(Snapshot(), MugBond)));

        var row = Assert.Single(Rows(Cast(Snapshot(), MugBond, new CastRequest("p-b"))));
        Assert.Equal(("roll_pair_transform", "p-b", "TARGET"), (row.EffectKind, row.TargetPlayerId, row.TargetRole));
        Assert.Equal("min", ((JsonElement?)row.EffectParams).Text("op"));
        Assert.Equal(["p-a", "p-b"], row.CastInputs!.Value.GetProperty("pair").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public void Stir_the_Pot_swaps_two_other_players_and_never_the_caster()
    {
        Assert.Equal("invalid_cast_target", Code(() => Cast(Snapshot(), StirThePot, new CastRequest(ChosenPlayerIds: ["p-b"]))));
        Assert.Equal("invalid_cast_target", Code(() => Cast(Snapshot(), StirThePot, new CastRequest(ChosenPlayerIds: ["p-a", "p-b"]))));

        var row = Assert.Single(Rows(Cast(Snapshot(), StirThePot, new CastRequest(ChosenPlayerIds: ["p-b", "p-c"]))));
        Assert.Equal(("swap", null, "TABLE"), (((JsonElement?)row.EffectParams).Text("op"), row.TargetPlayerId, row.TargetRole));
        Assert.Equal(["p-b", "p-c"], row.CastInputs!.Value.GetProperty("pair").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public void Tea_Leaf_steals_the_whole_modifier_for_the_round()
    {
        var rows = Rows(Cast(Snapshot(modifiers: (0, 4, 0)), TeaLeaf, new CastRequest("p-b")));

        Assert.Equal(2, rows.Count);
        Assert.Equal(("p-b", "set_modifier", 0, false), (rows[0].TargetPlayerId, rows[0].EffectKind, ((JsonElement?)rows[0].EffectParams).Int("value"), rows[0].Negated));
        Assert.Equal(("p-a", "flat_modifier", 4), (rows[1].TargetPlayerId, rows[1].EffectKind, ((JsonElement?)rows[1].EffectParams).Int("delta")));
        Assert.Equal(4, rows[0].CastInputs.Int("stolen_amount"));
    }

    [Fact]
    public void Bes_Tea_copies_the_targets_modifier_onto_the_caster_for_the_round_and_needs_another_target()
    {
        var row = Assert.Single(Rows(Cast(Snapshot(modifiers: (0, 6, 0)), BesTea, new CastRequest("p-b"))));

        Assert.Equal(("p-a", "set_modifier", 6, "CASTER", false, false),
            (row.TargetPlayerId, row.EffectKind, ((JsonElement?)row.EffectParams).Int("value"), row.TargetRole, row.TargetPending, row.Negated));
        Assert.Equal(6, row.CastInputs.Int("source_modifier"));
        Assert.Equal("invalid_cast_target", Code(() => Cast(Snapshot(), BesTea)));
        Assert.Equal("invalid_cast_target", Code(() => Cast(Snapshot(), BesTea, new CastRequest("p-a"))));
    }

    [Fact]
    public void A_live_block_copy_ward_blocks_Bes_Tea_and_a_countered_one_does_not()
    {
        var (wardCast, wardEffect) = WardOn("p-b", """{"domain": ["modifier"], "polarity": ["positive", "negative"], "block_copy": true}""");

        var live = Assert.Single(Rows(Cast(Snapshot(modifiers: (0, 9, 0), casts: [wardCast], effects: [wardEffect]), BesTea, new CastRequest("p-b"))));
        Assert.True(live.Negated);
        Assert.Equal(wardCast.Id, live.CastInputs.GuidOf("ward_blocked_by"));

        var countered = Snapshot(modifiers: (0, 9, 0), casts: [wardCast with { Negated = true }], effects: [wardEffect]);
        var copied = Assert.Single(Rows(Cast(countered, BesTea, new CastRequest("p-b"))));
        Assert.Equal((false, 9), (copied.Negated, ((JsonElement?)copied.EffectParams).Int("value")));
    }

    [Fact]
    public void Spillage_moves_half_the_targets_modifier_flooring_toward_negative_infinity()
    {
        var rows = Rows(Cast(Snapshot(modifiers: (0, -3, 0)), Spillage, new CastRequest("p-b")));

        Assert.Equal(new (string?, string?, int?)[] { ("p-b", "flat_modifier", 2), ("p-a", "flat_modifier", -2) },
            rows.Select(r => (r.TargetPlayerId, r.EffectKind, ((JsonElement?)r.EffectParams).Int("delta"))));
    }

    [Fact]
    public void A_negative_modifier_ward_blocks_the_whole_steal_and_marks_it()
    {
        var (wardCast, wardEffect) = WardOn("p-b", """{"domain": ["modifier"], "polarity": ["negative"]}""");
        var s = Snapshot(modifiers: (0, 5, 0), casts: [wardCast], effects: [wardEffect]);

        var rows = Rows(Cast(s, TeaLeaf, new CastRequest("p-b")));

        Assert.All(rows, r => Assert.True(r.Negated));
        var marker = rows[0].CastInputs;
        Assert.Equal(wardCast.Id, marker.GuidOf("ward_blocked_by"));
        Assert.Equal(("Eternal Steep", "p-b", 5, 0), (marker.Text("ward_card_name"), marker.Text("ward_target"), marker.Int("would_be_before"), marker.Int("would_be_after")));
        Assert.False(rows[1].CastInputs.Has("ward_blocked_by"));
    }

    [Fact]
    public void Chainge_of_Heart_swaps_modifiers_and_a_ward_on_the_losing_side_blocks_it()
    {
        var plain = Rows(Cast(Snapshot(modifiers: (1, 4, 0)), Chainge, new CastRequest("p-b")));
        Assert.Equal((3, -3), (((JsonElement?)plain[0].EffectParams).Int("delta")!.Value, ((JsonElement?)plain[1].EffectParams).Int("delta")!.Value));
        Assert.Equal(plain[0].Id, plain[1].SourceCastId);
        Assert.All(plain, r => Assert.False(r.Negated));

        // p-b loses 4 -> 1, and holds the ward.
        var (wardCast, wardEffect) = WardOn("p-b", """{"domain": ["modifier"], "polarity": ["negative"]}""");
        var blocked = Rows(Cast(Snapshot(modifiers: (1, 4, 0), casts: [wardCast], effects: [wardEffect]), Chainge, new CastRequest("p-b")));
        Assert.All(blocked, r => Assert.True(r.Negated));
        Assert.Equal(("p-b", 4, 1), (blocked[0].CastInputs.Text("ward_target"), blocked[0].CastInputs.Int("would_be_before"), blocked[0].CastInputs.Int("would_be_after")));
    }

    [Fact]
    public void Bitter_Leech_writes_an_anchor_cast_and_its_active_effect()
    {
        var d = Cast(Snapshot(), BitterLeech, new CastRequest("p-b"));

        var row = Assert.Single(Rows(d));
        Assert.Equal(("persistent_modifier_transfer", "p-b", 1), (row.EffectKind, row.TargetPlayerId, ((JsonElement?)row.EffectParams).Int("per_round_delta")));
        var persist = Assert.Single(Recorded(d));
        Assert.Equal((row.Id, (int?)3), (persist.SourceCastId, persist.RoundsRemaining));
    }

    [Fact]
    public void Tea_Heist_pins_the_victims_held_card_and_refuses_an_empty_hand()
    {
        var stolen = Guid.NewGuid();
        Assert.Equal("heist_target_empty_hand", Code(() => Cast(Snapshot(), TeaHeist, new CastRequest("p-b"))));

        var row = Assert.Single(Rows(Cast(Snapshot(deck: [new DeckInstanceRow(stolen, Yorkshire.Id, "held", "p-b")]), TeaHeist, new CastRequest("p-b"))));
        Assert.Equal(("card_heist", stolen), (row.EffectKind, row.CastInputs.GuidOf("stolen_instance_id")));
    }

    // ---- Wild Brew Surge

    [Fact]
    public void Wild_Brew_Surge_branch_1_arms_the_same_reset_as_Kettle_Crash()
    {
        var rows = Rows(Cast(Snapshot(), Wild, dice: new ScriptedDieRoller(1)));

        Assert.Equal(["reset_persistent_modifier", "wild_dispatch"], rows.Select(r => r.EffectKind));
        Assert.Equal(1, rows[1].CastInputs.Int("branch"));
    }

    [Fact]
    public void Wild_Brew_Surge_branch_2_arms_three_for_the_caster_and_branch_4_a_table_reroll_placeholder()
    {
        var two = Rows(Cast(Snapshot(), Wild, dice: new ScriptedDieRoller(2)));
        Assert.Equal(new (string?, string?, bool)[] { ("p-a", "persistent_modifier_transfer", false), (null, "wild_dispatch", false) },
            two.Select(r => (r.TargetPlayerId, r.EffectKind, r.TargetPending)));
        Assert.Equal(3, ((JsonElement?)two[0].EffectParams).Int("delta"));

        var four = Rows(Cast(Snapshot(), Wild, dice: new ScriptedDieRoller(4)));
        var placeholder = Assert.Single(four, r => r.EffectKind == "forced_reroll");
        Assert.Equal((null, true, "TABLE"), (placeholder.TargetPlayerId, placeholder.TargetPending, placeholder.TargetRole));
    }

    [Fact]
    public void Wild_Brew_Surge_branch_3_swaps_with_a_random_other_player_as_a_transfer_pair()
    {
        var dice = new ScriptedDieRoller(3, 2);
        var rows = Rows(Cast(Snapshot(modifiers: (1, 2, 6)), Wild, dice: dice));

        Assert.Equal([6, 2], dice.Requests);
        Assert.Equal(("p-a", 5), (rows[0].TargetPlayerId, ((JsonElement?)rows[0].EffectParams).Int("delta")));
        Assert.Equal(("p-c", -5, rows[0].Id), (rows[1].TargetPlayerId, ((JsonElement?)rows[1].EffectParams).Int("delta"), rows[1].SourceCastId));
        Assert.Equal((1, 6), (rows[1].CastInputs.Int("p1_modifier"), rows[1].CastInputs.Int("p2_modifier")));
        Assert.Equal("p-c", ((JsonElement?)rows[2].EffectParams).Text("swapped_with"));
    }

    [Fact]
    public void Wild_Brew_Surge_branch_5_swaps_the_highest_and_lowest_participant()
    {
        var rows = Rows(Cast(Snapshot(modifiers: (2, 7, -1)), Wild, dice: new ScriptedDieRoller(5)));

        Assert.Equal(("p-b", "p-c"), (rows[0].TargetPlayerId, rows[1].TargetPlayerId));
        Assert.Equal(["p-b", "p-c"], rows[2].EffectParams!.Value.GetProperty("swapped").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public void Wild_Brew_Surge_branch_5_leaves_ties_to_be_rolled_off_and_does_nothing_when_everyone_is_level()
    {
        var row = Assert.Single(Rows(Cast(Snapshot(modifiers: (7, 7, -1)), Wild, dice: new ScriptedDieRoller(5))));
        Assert.Equal("""{"highest":["p-a","p-b"],"lowest":["p-c"]}""", row.EffectParams!.Value.GetRawText());
        Assert.Equal("{}", Assert.Single(Rows(Cast(Snapshot(modifiers: (2, 2, 2)), Wild, dice: new ScriptedDieRoller(5)))).EffectParams!.Value.GetRawText());
    }

    [Fact]
    public void Wild_Brew_Surge_branch_6_defers_the_tea_maker_choice_and_returns_the_override()
    {
        var d = Cast(Snapshot(), Wild, dice: new ScriptedDieRoller(6));

        var rows = Rows(d);
        Assert.Equal(("tea_maker_override", true, "WILD"), (rows[0].EffectKind, rows[0].TargetPending, rows[0].TargetRole));
        Assert.Equal(6, ((JsonElement?)rows[1].EffectParams).Int("branch"));
        Assert.Equal(rows[0].Id, d.Result);
    }

    // ---- Generic effect rows

    [Fact]
    public void A_compound_card_emits_one_row_per_effect_in_order_and_leaves_the_caster_die_pending()
    {
        var rows = Rows(Cast(Snapshot(), ColdTea, new CastRequest("p-b")));

        Assert.Equal(new (string?, string?, string?)[] { ("p-b", "flat_modifier", "TARGET"), ("p-a", "dice_modifier", "CASTER") },
            rows.Select(r => (r.TargetPlayerId, r.EffectKind, r.TargetRole)));
        Assert.Equal(-3, ((JsonElement?)rows[0].EffectParams).Int("delta"));
        Assert.Null(rows[1].CastInputs);
    }

    [Fact]
    public void Kettle_Crash_changes_nothing_until_the_round_resolves()
    {
        var d = Cast(Snapshot(modifiers: (5, -4, 9)), KettleCrash);

        Assert.Equal([typeof(ReturnCardToDeck), typeof(InsertSpellCast)], d.Writes.Select(w => w.GetType()));
        var row = Assert.Single(Rows(d));
        Assert.Equal((null, false, "reset_persistent_modifier", "TABLE"), (row.TargetPlayerId, row.TargetPending, row.EffectKind, row.TargetRole));
    }

    [Fact]
    public void A_chosen_player_tick_writes_one_anchor_per_pick_at_cast_time_without_rolling()
    {
        var d = Cast(Snapshot(), TickChosen, new CastRequest(ChosenPlayerIds: ["p-b"]));

        var row = Assert.Single(Rows(d));
        Assert.Equal(("p-b", false, "per_round_dice_tick", "CHOSEN_PLAYERS"), (row.TargetPlayerId, row.TargetPending, row.EffectKind, row.TargetRole));
        Assert.Null(row.CastInputs);
        Assert.Equal(row.Id, Assert.Single(Recorded(d)).SourceCastId);
        Assert.Equal("invalid_cast_target", Code(() => Cast(Snapshot(), TickChosen, new CastRequest(ChosenPlayerIds: ["p-b", "p-c"]))));
    }

    [Fact]
    public void A_declared_number_card_writes_a_one_round_sentinel_effect()
    {
        Assert.Equal("invalid_declared_number", Code(() => Cast(Snapshot(), Saucer, new CastRequest(DeclaredNumber: 21))));
        Assert.Equal("invalid_declared_number", Code(() => Cast(Snapshot(), Saucer)));

        var d = Cast(Snapshot(), Saucer, new CastRequest(DeclaredNumber: 7));
        var row = Assert.Single(Rows(d));
        var sentinel = Assert.Single(d.Writes.OfType<InsertActiveEffect>());
        Assert.Equal(("p-a", row.Id, 1, """{"number":7}"""), (sentinel.TargetPlayerId, sentinel.SourceCastId, sentinel.RoundsRemaining, sentinel.EffectParamsJson));
    }

    [Fact]
    public void A_table_placeholder_waits_for_the_close_time_fan_out()
    {
        var row = Assert.Single(Rows(Cast(Snapshot(), TableReroll)));
        Assert.Equal((null, true, "TABLE"), (row.TargetPlayerId, row.TargetPending, row.TargetRole));
    }

    [Fact]
    public void A_chosen_player_die_rolls_at_cast_time_for_each_pick()
    {
        Assert.Equal("invalid_cast_target", Code(() => Cast(Snapshot(), DiceChosen, new CastRequest(ChosenPlayerIds: ["p-a", "p-b", "p-c"]))));

        var dice = new ScriptedDieRoller(1, 2, 4, 4);
        var d = Cast(Snapshot(), DiceChosen, new CastRequest(ChosenPlayerIds: ["p-b", "p-c"]), dice);

        Assert.Equal([3, 8], Rows(d).Select(r => r.CastInputs.Int("dice_roll")!.Value));
        Assert.Equal(["p-b", "p-c"], Recorded(d).Select(e => e.TargetPlayerId));
    }

    // ---- Genie in the Teapot (#316)

    [Fact]
    public void Genie_resolves_the_named_card_and_tags_every_row_with_it()
    {
        var d = Cast(Snapshot(), Genie, new CastRequest("p-b", InvokedCardName: "Yorkshire Terror"), inDeck: new HashSet<Guid> { Yorkshire.Id });

        Assert.Equal("forced_reroll", Assert.Single(Rows(d)).EffectKind);
        var tag = Assert.Single(d.Writes.OfType<MergeCastInputs>());
        Assert.Equal("""{"invoked_card":"Yorkshire Terror"}""", tag.PatchJson);
        Assert.Equal(Yorkshire.Id, Assert.Single(Recorded(d)).CardId);
    }

    [Fact]
    public void Genie_refuses_what_it_cannot_invoke()
    {
        var inDeck = new HashSet<Guid> { Yorkshire.Id, TeaLeaf.Id, Detox.Id };
        string Refusal(CastRequest r) => Code(() => Cast(Snapshot(), Genie, r, inDeck: inDeck));

        Assert.Equal("cast_choice_required", Refusal(new CastRequest("p-b")));
        Assert.Equal("cast_choice_required", Refusal(new CastRequest("p-b", InvokedCardName: "No Such Card")));
        Assert.Equal("cast_choice_required", Refusal(new CastRequest("p-b", InvokedCardName: "Greater Detox")));
        Assert.Equal("cast_choice_required", Refusal(new CastRequest("p-b", InvokedCardName: "Tea Leaf")));
        Assert.Equal("cast_choice_required", Refusal(new CastRequest("p-b", InvokedCardName: "Steaming Mug Bond")));
        Assert.Equal("cast_choice_required", Refusal(new CastRequest(InvokedCardName: "Yorkshire Terror")));
        Assert.Equal("cast_choice_required", Code(() => Cast(Snapshot(), Genie, new CastRequest("p-b", InvokedCardName: "Yorkshire Terror"))));
    }

    // ---- set_spell_cast_target

    private static SpellCastRow Deferred(string caster = "p-a") =>
        new(Guid.NewGuid(), Round, caster, Instance, null, true, "forced_reroll", J("{}"), null, Now, null, false, 5, "TARGET",
            null, null, null, null, 0, null);

    [Fact]
    public void Naming_a_deferred_target_attaches_it_to_the_open_layer_0_window_and_records_its_effect()
    {
        var cast = Deferred();
        var window = new ReactionWindowRow(Guid.NewGuid(), Round, 0, "open");

        var d = SpellCasting.SetTarget(Snapshot("closed", casts: [cast], windows: [window]), Round, cast.Id, "p-a", "p-b");

        Assert.Equal(new SetCastTarget(cast.Id, "p-b"), d.Writes[0]);
        var attach = Assert.IsType<AttachCastsToWindow>(d.Writes[1]);
        Assert.Equal(window.Id, attach.WindowId);
        Assert.Equal([cast.Id], attach.CastIds);
        var persist = Assert.IsType<InsertActiveEffect>(d.Writes[2]);
        Assert.Equal((cast.Id, "p-b", "p-a"), (persist.SourceCastId, persist.TargetPlayerId, persist.CasterId));
    }

    [Fact]
    public void Naming_a_target_with_no_open_window_attaches_nothing()
    {
        var cast = Deferred();
        var d = SpellCasting.SetTarget(Snapshot("closed", casts: [cast]), Round, cast.Id, "p-a", "p-b");
        Assert.DoesNotContain(d.Writes, w => w is AttachCastsToWindow);
    }

    [Fact]
    public void Naming_a_target_refuses_with_its_codes()
    {
        var cast = Deferred();
        var named = cast with { Id = Guid.NewGuid(), TargetPending = false, TargetPlayerId = "p-b" };
        var s = Snapshot("closed", casts: [cast, named]);

        Assert.Equal("cast_not_found", Code(() => SpellCasting.SetTarget(s, Round, Guid.NewGuid(), "p-a", "p-b")));
        Assert.Equal("cast_not_found", Code(() => SpellCasting.SetTarget(s, PrevRound, cast.Id, "p-a", "p-b")));
        Assert.Equal("not_cast_caster", Code(() => SpellCasting.SetTarget(s, Round, cast.Id, "p-b", "p-c")));
        Assert.Equal("cast_not_awaiting_target", Code(() => SpellCasting.SetTarget(s, Round, named.Id, "p-a", "p-c")));
        Assert.Equal("round_not_open_for_casting", Code(() => SpellCasting.SetTarget(Snapshot("open", casts: [cast]), Round, cast.Id, "p-a", "p-b")));
        Assert.Equal("invalid_cast_target", Code(() => SpellCasting.SetTarget(s, Round, cast.Id, "p-a", "p-a")));
        Assert.Equal("invalid_cast_target", Code(() => SpellCasting.SetTarget(s, Round, cast.Id, "p-a", "p-z")));
    }

    [Fact]
    public void SetTarget_refuses_table_and_all_other_players_placeholders()
    {
        var open = Snapshot();
        var inDeck = new HashSet<Guid> { ScaldingPour.Id, BoilOver.Id };

        (SpellCastRow Placeholder, DeckInstanceRow Deck) PlaceFor(SpellCardRow card, CastRequest? req = null, IDieRoller? dice = null)
        {
            var inst = Guid.NewGuid();
            var d = SpellCasting.Cast(open with { InDeckCardIds = [.. inDeck] }, Round, "p-a", new HeldCard(inst, card.Id), req ?? new CastRequest(), dice ?? new NoDiceRoller());
            var row = Assert.Single(Rows(d), r => r.TargetPending);
            return (row, new DeckInstanceRow(inst, card.Id, "in_deck", null));
        }

        var cases = new[]
        {
            PlaceFor(ScaldingPour),
            PlaceFor(KettleStorm),
            PlaceFor(BoilOver),
            PlaceFor(Wild, dice: new ScriptedDieRoller(4)),
            PlaceFor(Genie, new CastRequest(InvokedCardName: "Scalding Pour")),
            PlaceFor(Genie, new CastRequest(InvokedCardName: "Boil Over")),
        };

        var placeholders = cases.Select(x => x.Placeholder).ToList();
        var deck = cases.Select(x => x.Deck).ToList();
        var closed = Snapshot("closed", casts: placeholders, deck: deck);
        var fannedOut = ActiveEffectPersistence.FanOut(closed, [], Round, null, new NoDiceRoller())
            .OfType<InsertSpellCast>().Select(w => w.Row);
        var afterClose = Snapshot("closed", casts: [.. placeholders, .. fannedOut], deck: deck);

        foreach (var ph in placeholders)
            Assert.Equal("cast_not_awaiting_target", Code(() => SpellCasting.SetTarget(afterClose, Round, ph.Id, "p-a", "p-b")));
    }

    [Fact]
    public void SetTarget_accepts_deferred_opponent_player_and_wild_branch_6_casts()
    {
        var open = Snapshot();

        (SpellCastRow Cast, DeckInstanceRow Deck) DeferFor(SpellCardRow card, IDieRoller? dice = null)
        {
            var inst = Guid.NewGuid();
            var d = SpellCasting.Cast(open, Round, "p-a", new HeldCard(inst, card.Id), new CastRequest(), dice ?? new NoDiceRoller());
            var row = Assert.Single(Rows(d), r => r.TargetPending);
            return (row, new DeckInstanceRow(inst, card.Id, "in_deck", null));
        }

        var (opponent, oppDeck) = DeferFor(Yorkshire);
        var (playerCard, playerDeck) = DeferFor(BrewersBlessing);
        var (wild6, wildDeck) = DeferFor(Wild, new ScriptedDieRoller(6));

        var closed = Snapshot("closed", casts: [opponent, playerCard, wild6], deck: [oppDeck, playerDeck, wildDeck]);

        var dOpp = SpellCasting.SetTarget(closed, Round, opponent.Id, "p-a", "p-b");
        Assert.True(dOpp.Result);
        Assert.Equal(new SetCastTarget(opponent.Id, "p-b"), dOpp.Writes[0]);
        Assert.Equal("invalid_cast_target", Code(() => SpellCasting.SetTarget(closed, Round, opponent.Id, "p-a", "p-a")));

        var dPlayerSelf = SpellCasting.SetTarget(closed, Round, playerCard.Id, "p-a", "p-a");
        Assert.True(dPlayerSelf.Result);
        Assert.Equal(new SetCastTarget(playerCard.Id, "p-a"), dPlayerSelf.Writes[0]);

        var dPlayerOther = SpellCasting.SetTarget(closed, Round, playerCard.Id, "p-a", "p-b");
        Assert.True(dPlayerOther.Result);
        Assert.Equal(new SetCastTarget(playerCard.Id, "p-b"), dPlayerOther.Writes[0]);

        Assert.Equal("WILD", wild6.TargetRole);
        var dWild = SpellCasting.SetTarget(closed, Round, wild6.Id, "p-a", "p-c");
        Assert.True(dWild.Result);
        Assert.Equal(new SetCastTarget(wild6.Id, "p-c"), dWild.Writes[0]);
    }

    // ---- end_active_effect

    private static DispelTarget Target(Guid id, string tier = "rare", bool undispellable = false) => new(id, "p-b", tier, Room, undispellable);

    [Fact]
    public void A_dispel_spends_the_card_and_logs_which_effect_it_ended()
    {
        var effect = Guid.NewGuid();

        var d = SpellCasting.EndEffect(Snapshot(), Round, "p-a", Holding(Detox), effect, Target(effect));

        Assert.Equal(new ReturnCardToDeck(Instance), d.Writes[0]);
        var row = Assert.IsType<InsertSpellCast>(d.Writes[1]).Row;
        Assert.Equal(("dispel", "p-b", effect), (row.EffectKind, row.TargetPlayerId, ((JsonElement?)row.EffectParams).GuidOf("ended_effect_id")));
        Assert.Equal(2, d.Writes.Count);
    }

    [Fact]
    public void Greater_Detox_cannot_dispel_an_undispellable_effect()
    {
        var effect = Guid.NewGuid();
        Assert.Equal("effect_undispellable", Code(() => SpellCasting.EndEffect(Snapshot(), Round, "p-a", Holding(Detox), effect, Target(effect, "epic", undispellable: true))));
    }

    [Fact]
    public void A_dispel_refuses_with_its_codes()
    {
        var effect = Guid.NewGuid();
        Assert.Equal("round_not_found", Code(() => SpellCasting.EndEffect(null, Round, "p-a", Holding(Detox), effect, Target(effect))));
        Assert.Equal("round_not_open_for_casting", Code(() => SpellCasting.EndEffect(Snapshot("closed"), Round, "p-a", Holding(Detox), effect, Target(effect))));
        Assert.Equal("no_held_card", Code(() => SpellCasting.EndEffect(Snapshot(), Round, "p-a", null, effect, Target(effect))));
        Assert.Equal("held_card_cannot_dispel", Code(() => SpellCasting.EndEffect(Snapshot(), Round, "p-a", Holding(Yorkshire), effect, Target(effect))));
        Assert.Equal("active_effect_not_found", Code(() => SpellCasting.EndEffect(Snapshot(), Round, "p-a", Holding(Detox), effect, null)));
        Assert.Equal("held_card_cannot_dispel", Code(() => SpellCasting.EndEffect(Snapshot(), Round, "p-a", Holding(Detox), effect, Target(effect, "common"))));
        Assert.Equal("active_effect_not_in_room", Code(() => SpellCasting.EndEffect(Snapshot(), Round, "p-a", Holding(Detox), effect, Target(effect) with { RoomId = Guid.NewGuid() })));
    }

    [Fact]
    public void A_card_with_no_single_effect_row_reaches_the_tier_check_as_SQL_did()
    {
        var effect = Guid.NewGuid();
        Assert.Equal("held_card_cannot_dispel", Code(() => SpellCasting.EndEffect(Snapshot(), Round, "p-a", Holding(TeaLeaf), effect, Target(effect))));
    }

    [Fact]
    public void A_player_who_owes_a_compelled_cast_may_dispel_while_the_round_is_closed()
    {
        var effect = Guid.NewGuid();
        var compel = Compel("p-a");
        var d = SpellCasting.EndEffect(Snapshot("closed", casts: [compel]), Round, "p-a", Holding(Detox), effect, Target(effect));
        AssertFinishesCompelled(d.Writes, compel.Id);
    }

    /// <summary>_rr_finish_compelled_cast's port (#664): the placeholders fan out (none here), then the cast is stamped compelled_by.</summary>
    private static void AssertFinishesCompelled(IReadOnlyList<Write> writes, Guid brewmageddon)
    {
        Assert.Equal(new MergeCastInputs(Round, Instance, "p-a", $$"""{"compelled_by":"{{brewmageddon}}"}"""), writes[^1]);
    }

    [Fact]
    public void The_ward_block_marker_has_the_shape_the_resolver_reads()
    {
        var id = Guid.NewGuid();
        var m = SpellCasting.WardBlockMarker(id, "Bag for Life", "p-b", 3, 0);
        Assert.Equal($$"""{"ward_blocked_by":"{{id}}","ward_card_name":"Bag for Life","ward_target":"p-b","would_be_before":3,"would_be_after":0}""", m.ToJsonString());
    }

    private static RoundSnapshot WithoutPreviousRound(RoundSnapshot s) =>
        s with { Rounds = [.. s.Rounds.Where(r => r.Id != PrevRound)] };

    private static RoundSnapshot WithoutPlayer(RoundSnapshot s, string player) =>
        s with { RoundParticipants = [.. s.RoundParticipants.Where(p => p.RoundId != Round || p.PlayerId != player)] };

    [Fact]
    public void Last_Drip_with_nobody_to_name_is_refused_and_stays_in_hand()
    {
        Assert.Equal("no_previous_round", Code(() => Cast(WithoutPreviousRound(Snapshot()), LastDrip)));
        Assert.Equal("last_tea_maker_absent", Code(() => Cast(WithoutPlayer(Snapshot(), "p-a"), LastDrip, player: "p-b")));
        Assert.Single(Rows(Cast(Snapshot(), LastDrip, player: "p-b")));
    }

    [Fact]
    public void Genie_cannot_name_Last_Drip_with_nobody_to_name()
    {
        var req = new CastRequest(InvokedCardName: "Last Drip");
        var deck = new HashSet<Guid> { LastDrip.Id };
        Assert.Equal("no_previous_round", Code(() => Cast(WithoutPreviousRound(Snapshot()), Genie, req, inDeck: deck)));
        Assert.Single(Rows(Cast(Snapshot(), Genie, req, inDeck: deck)));
    }

    [Fact]
    public void A_compelled_Last_Drip_with_nobody_to_name_has_no_legal_target()
    {
        var instance = new DeckInstanceRow(Guid.NewGuid(), LastDrip.Id, "held", "p-b");
        var s = Snapshot(deck: [instance]);
        Assert.True(Compelled.HasLegalTarget(s, Round, "p-b", instance.Id, new HashSet<Guid>()));
        Assert.False(Compelled.HasLegalTarget(WithoutPreviousRound(s), Round, "p-b", instance.Id, new HashSet<Guid>()));
    }

    // ---- Modifiers as they stand when a card is played (#725)

    private static RoundSnapshot After(RoundSnapshot s, Decision<Guid?> d) => SnapshotPatcher.Apply(s, d.Writes);

    private static List<int> Deltas(Decision<Guid?> d) => [.. Rows(d).Where(r => r.EffectKind == "persistent_modifier_transfer").Select(r => r.EffectParams.Int("delta")!.Value)];

    [Fact]
    public void Tea_Leaf_and_Bes_Tea_take_the_modifier_the_target_has_by_then()
    {
        var s = Snapshot(modifiers: (0, 2, 0)) with { DeckInstances = [new DeckInstanceRow(Instance, BrewersBlessing.Id, "held", "p-a")] };
        s = After(s, Cast(s, BrewersBlessing, new CastRequest("p-b"), player: "p-c"));

        Assert.Equal(7, Rows(Cast(s, TeaLeaf, new CastRequest("p-b")))[1].EffectParams.Int("delta"));
        Assert.Equal(3, Rows(Cast(s, Spillage, new CastRequest("p-b")))[1].EffectParams.Int("delta"));
        Assert.Equal(7, Rows(Cast(s, BesTea, new CastRequest("p-b"))).Single().EffectParams.Int("value"));
    }

    [Fact]
    public void A_second_swap_in_a_round_moves_what_the_first_one_left()
    {
        var s = Snapshot(modifiers: (0, 5, 2));
        s = After(s, Cast(s, Chainge, new CastRequest("p-b"))); // p-a 5, p-b 0

        Assert.Equal([3, -3], Deltas(Cast(s, Chainge, new CastRequest("p-a"), player: "p-c")));
    }

    [Fact]
    public void A_swap_after_Kettle_Crash_moves_nothing_left_to_move()
    {
        var s = Snapshot(modifiers: (0, 5, 2)) with { DeckInstances = [new DeckInstanceRow(Instance, KettleCrash.Id, "held", "p-a")] };
        s = After(s, Cast(s, KettleCrash));

        Assert.Equal([0, 0], Deltas(Cast(s, Chainge, new CastRequest("p-b"))));
    }

    [Fact]
    public void A_swap_counts_the_modifier_Bitter_Leech_took_at_the_start_of_the_round()
    {
        var leech = new SpellCastRow(Guid.NewGuid(), PrevRound, "p-c", Instance, "p-b", false, "persistent_modifier_transfer",
            J("""{"per_round_delta": 1}"""), null, Now.AddHours(-2), null, false, 1, "TARGET", null, null, null, null, 0, null);
        var s = Snapshot(casts: [leech], modifiers: (1, 4, 0),
            effects: [new ActiveEffectRow(Guid.NewGuid(), Room, "p-b", "p-c", leech.Id, BitterLeech.Id, "persistent_modifier_transfer",
                J("""{"per_round_delta": 1}""")!.Value, null, Now.AddHours(-2), false, null)]);

        Assert.Equal([2, -2], Deltas(Cast(s, Chainge, new CastRequest("p-b")))); // 1 and 3
    }

    [Theory]
    [InlineData(1, 6)] // The swap would raise p-b.
    [InlineData(6, 1)] // It would lower p-b.
    public void Bag_for_Life_stops_a_swap_either_way(int target, int caster)
    {
        var s = Snapshot(modifiers: (caster, target, 0));
        var (cast, effect) = WardOn("p-b", """{"domain": ["modifier"], "polarity": ["positive", "negative"]}""");
        s = s with { SpellCasts = [cast], ActiveEffects = [effect] };

        Assert.All(Rows(Cast(s, Chainge, new CastRequest("p-b"))), r => Assert.True(r.Negated));
        Assert.All(Rows(Cast(s, Wild, dice: new ScriptedDieRoller(3, 1))).Where(r => r.EffectKind == "persistent_modifier_transfer"), r => Assert.True(r.Negated));
    }
}

/// <summary>The domain's own jsonb readers are internal; these are the few the tests need.</summary>
file static class CastJson
{
    private static JsonElement? Get(JsonElement? j, string key) =>
        j is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    public static bool Has(this JsonElement? j, string key) => j is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(key, out _);

    public static string? Text(this JsonElement? j, string key) => Get(j, key) is { } v ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText() : null;

    public static int? Int(this JsonElement? j, string key) => Get(j, key) is { ValueKind: JsonValueKind.Number } v ? v.GetInt32() : null;

    public static Guid? GuidOf(this JsonElement? j, string key) => Guid.TryParse(j.Text(key), out var g) ? g : null;
}
