using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests;

/// <summary>#672: the write bridges ported to C#. record_active_effect_if_persistent and the
/// placeholder fan-out (<see cref="ActiveEffectPersistence"/>), Brewmageddon's compelled set and forfeits
/// (<see cref="Compelled"/>) and the Round Replay scrap (<see cref="ReplayScrap"/>). Until the drop,
/// <c>WriteBridgesSqlParityTests</c> compared each against its SQL; these pin the same answers.</summary>
public class WriteBridgePortTests
{
    private static readonly Guid Room = Guid.NewGuid();
    private static readonly Guid OtherRoom = Guid.NewGuid();
    private static readonly Guid Round = Guid.NewGuid();
    private static readonly Guid PrevRound = Guid.NewGuid();
    private static readonly Guid OldRound = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);

    private static readonly SpellCardRow Kettle = Card("Cast-Iron Kettle", "SELF", "epic", duration: 5);
    private static readonly SpellCardRow BagForLife = Card("Bag for Life", "SELF", "rare");
    private static readonly SpellCardRow Jinx = Card("Jinxed Biscuit", "OPPONENT", "rare", duration: 3);
    private static readonly SpellCardRow Yorkshire = Card("Yorkshire Terror", "OPPONENT");
    private static readonly SpellCardRow PropheTea = Card("Prophe-Tea", "SELF", "epic");
    private static readonly SpellCardRow Drizzle = Card("Drizzle", "TABLE", duration: 2);
    private static readonly SpellCardRow Scalding = Card("Scalding Pour", "TABLE", "rare");
    private static readonly SpellCardRow Brewmageddon = Card("Brewmageddon", "TABLE", "epic");
    private static readonly SpellCardRow GreaterDetox = Card("Greater Detox", "CARD", "epic");
    private static readonly SpellCardRow LesserDetox = Card("Lesser Detox", "CARD");
    private static readonly SpellCardRow Genie = Card("Genie in the Teapot", "CARD", "epic");
    private static readonly SpellCardRow Heist = Card("Tea Heist", "OPPONENT", "rare");
    private static readonly SpellCardRow Stir = Card("Stir the Pot", "OPPONENT", "rare");
    private static readonly SpellCardRow Tantrum = Card("Tannin Tantrum", "CARD", castingTime: "R");
    private static readonly SpellCardRow Sugars = Card("Six Sugars", "SELF", castingTime: "R");
    private static readonly SpellCardRow Leech = Card("Bitter Leech", "OPPONENT", "rare", duration: 3);

    private static readonly SpellCardRow[] Cards =
        [Kettle, BagForLife, Jinx, Yorkshire, PropheTea, Drizzle, Scalding, Brewmageddon, GreaterDetox, LesserDetox, Genie, Heist, Stir, Tantrum, Sugars, Leech];

    private static readonly SpellCardEffectRow[] Effects =
    [
        new(Guid.NewGuid(), GreaterDetox.Id, "TARGET", "dispel", J("""{"tiers": ["rare", "epic"]}"""), 1),
        new(Guid.NewGuid(), LesserDetox.Id, "TARGET", "dispel", J("""{"tiers": ["common"]}"""), 1),
        new(Guid.NewGuid(), Yorkshire.Id, "TARGET", "forced_reroll", J("{}"), 1),
    ];

    private const string KettleWard = """{"domain": ["modifier", "roll"], "polarity": ["negative"]}""";
    private const string BagWard = """{"domain": ["modifier"], "polarity": ["positive", "negative"]}""";
    private const string JinxWard = """{"domain": ["modifier", "roll"], "polarity": ["positive"]}""";

    private static SpellCardRow Card(string name, string target, string tier = "common", int? duration = null, string castingTime = "A") =>
        new(Guid.NewGuid(), name, castingTime, target, tier, "", duration, null);

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static RoundSnapshot Snapshot(
        string status = "open", IEnumerable<SpellCastRow>? casts = null, IEnumerable<ActiveEffectRow>? effects = null,
        IEnumerable<DeckInstanceRow>? deck = null, IEnumerable<Guid>? inDeck = null, IEnumerable<RollRow>? rolls = null,
        string[]? excluded = null, RoundRow? round = null, IEnumerable<ModifierAdjustmentRow>? adjustments = null)
    {
        string[] players = ["p-a", "p-b", "p-c"];
        return new RoundSnapshot(
            Room, Now, [new RoomRow(Room, false), new RoomRow(OtherRoom, false)],
            [
                new RoundRow(OldRound, OtherRoom, "p-a", "resolved", Now.AddDays(-1), Now.AddDays(-1), Now.AddDays(-1), null, null, 0, 0, 0, [], null, null, null),
                new RoundRow(PrevRound, Room, "p-a", "resolved", Now.AddHours(-2), Now.AddHours(-1), Now.AddHours(-2), "p-a", 2, 0, 1, 0, [], null, null, null),
                round ?? new RoundRow(Round, Room, "p-a", status, Now, null, Now, null, null, 0, 0, 0, [], null, null, null),
            ],
            [
                .. players.Select(p => new RoundParticipantRow(Round, p, Now, excluded?.Contains(p) == true ? Now : null)),
                .. players.Select(p => new RoundParticipantRow(PrevRound, p, Now, null)),
                .. players.Select(p => new RoundParticipantRow(OldRound, p, Now, null)),
            ],
            [], [.. rolls ?? []], [.. casts ?? []], [.. effects ?? []], [.. deck ?? []], Cards, Effects,
            [.. players.Select(p => new RoomPlayerRow(Room, p, 7))], [.. adjustments ?? []],
            InDeckCardIds: [.. inDeck ?? []]);
    }

    private static SpellCastRow Cast(
        Guid round, string caster, string? target, string kind, string ep = "{}", long seq = 1, string? inputs = null,
        Guid? instance = null, string? role = "TARGET", bool pending = false) =>
        new(Guid.NewGuid(), round, caster, instance ?? Guid.NewGuid(), target, pending, kind, J(ep), null, Now, null, false, seq, role,
            inputs is null ? null : J(inputs), null, null, null, 0, null);

    private static ActiveEffectRow Effect(Guid room, SpellCastRow cast, SpellCardRow card, int? remaining) =>
        new(Guid.NewGuid(), room, cast.TargetPlayerId!, cast.CasterId, cast.Id, card.Id, cast.EffectKind!, cast.EffectParams!.Value,
            remaining, Now.AddDays(-1), false, null);

    // ---- record_active_effect_if_persistent

    [Fact]
    public void A_card_with_no_duration_records_nothing_unless_its_effect_persists()
    {
        var s = Snapshot();
        var cast = Cast(Round, "p-a", "p-b", "forced_reroll");
        Assert.Null(ActiveEffectPersistence.Record(s, [new InsertSpellCast(cast)], Room, "p-a", "p-b", Yorkshire.Id, "forced_reroll", J("{}"), cast.Id));

        var advantage = ActiveEffectPersistence.Record(s, [], Room, "p-a", "p-a", PropheTea.Id, "advantage", J("""{"persist": true}"""), cast.Id);
        Assert.Equal((null, false), (advantage!.RoundsRemaining, advantage.IsUndispellable));
        var cuppa = ActiveEffectPersistence.Record(s, [], Room, "p-a", "p-a", PropheTea.Id, "brewer_immunity",
            J("""{"persist": true, "undispellable": true}"""), cast.Id);
        Assert.True(cuppa!.IsUndispellable);
        // persist only counts for the kinds that use it.
        Assert.Null(ActiveEffectPersistence.Record(s, [], Room, "p-a", "p-a", PropheTea.Id, "flat_modifier", J("""{"persist": true}"""), cast.Id));

        var leech = ActiveEffectPersistence.Record(s, [], Room, "p-a", "p-b", Leech.Id, "persistent_modifier_transfer", J("{}"), cast.Id);
        Assert.Equal((Room, "p-b", "p-a", cast.Id, (int?)3), (leech!.RoomId, leech.TargetPlayerId, leech.CasterId, leech.SourceCastId, leech.RoundsRemaining));
    }

    [Fact]
    public void A_ward_is_suppressed_by_an_earlier_ward_whose_domain_and_polarity_both_overlap()
    {
        var jinxCast = Cast(PrevRound, "p-c", "p-b", "ward", JinxWard);
        var s = Snapshot(casts: [jinxCast], effects: [Effect(Room, jinxCast, Jinx, 3)]);
        var bag = Cast(Round, "p-b", "p-b", "ward", BagWard, seq: 9);
        var kettle = Cast(Round, "p-b", "p-b", "ward", KettleWard, seq: 9);

        // Bag for Life shares modifier and positive with the Jinx: blocked. The Kettle is negative only: recorded.
        Assert.Null(ActiveEffectPersistence.Record(s, [new InsertSpellCast(bag)], Room, "p-b", "p-b", BagForLife.Id, "ward", J(BagWard), bag.Id));
        var recorded = ActiveEffectPersistence.Record(s, [new InsertSpellCast(kettle)], Room, "p-b", "p-b", Kettle.Id, "ward", J(KettleWard), kettle.Id);
        Assert.Equal((int?)5, recorded!.RoundsRemaining);
    }

    [Fact]
    public void In_one_round_only_the_earlier_cast_ward_blocks_and_a_carried_ward_from_another_room_does_too()
    {
        var s = Snapshot();
        var first = Cast(Round, "p-a", "p-c", "ward", BagWard);
        var second = Cast(Round, "p-c", "p-c", "ward", KettleWard);
        List<Write> writes = [new InsertSpellCast(first)];
        writes.Add(ActiveEffectPersistence.Record(s, writes, Room, "p-a", "p-c", BagForLife.Id, "ward", J(BagWard), first.Id)!);
        writes.Add(new InsertSpellCast(second));
        Assert.Null(ActiveEffectPersistence.Record(s, writes, Room, "p-c", "p-c", Kettle.Id, "ward", J(KettleWard), second.Id));

        // The later-seq ward recorded first does not block the earlier one.
        List<Write> reversed = [new InsertSpellCast(first), new InsertSpellCast(second)];
        reversed.Add(ActiveEffectPersistence.Record(s, reversed, Room, "p-c", "p-c", Kettle.Id, "ward", J(KettleWard), second.Id)!);
        Assert.NotNull(ActiveEffectPersistence.Record(s, reversed, Room, "p-a", "p-c", BagForLife.Id, "ward", J(BagWard), first.Id));

        // A Kettle from yesterday's room still stands on p-a (#475).
        var carried = Cast(OldRound, "p-a", "p-a", "ward", KettleWard);
        var withCarry = Snapshot(casts: [carried], effects: [Effect(OtherRoom, carried, Kettle, 5)]);
        var bag = Cast(Round, "p-a", "p-a", "ward", BagWard, seq: 9);
        Assert.Null(ActiveEffectPersistence.Record(withCarry, [new InsertSpellCast(bag)], Room, "p-a", "p-a", BagForLife.Id, "ward", J(BagWard), bag.Id));
    }

    // ---- _fan_out_table_placeholder_casts

    [Fact]
    public void Placeholders_fan_out_to_every_participant_roll_their_dice_and_record_lasting_effects()
    {
        var drizzleInstance = Guid.NewGuid();
        var scaldingInstance = Guid.NewGuid();
        var drizzle = Cast(Round, "p-b", null, "dice_modifier", """{"dice": "2d4"}""", instance: drizzleInstance, role: "TABLE", pending: true);
        var scalding = Cast(Round, "p-a", null, "flat_modifier", """{"delta": -3}""", seq: 2, instance: scaldingInstance, role: "ALL_OTHER_PLAYERS", pending: true);
        var s = Snapshot(casts: [drizzle, scalding], excluded: ["p-c"],
            deck: [new(drizzleInstance, Drizzle.Id, "in_deck", null), new(scaldingInstance, Scalding.Id, "in_deck", null)]);
        var dice = new ScriptedDieRoller(1, 2, 3, 4, 4, 4);

        var writes = ActiveEffectPersistence.FanOut(s, [], Round, null, dice);

        var rows = writes.OfType<InsertSpellCast>().Select(w => w.Row).ToList();
        // Every participant, the excluded one too, as SQL did; ALL_OTHER_PLAYERS skips its caster.
        Assert.Equal(["p-a", "p-b", "p-c", "p-b", "p-c"], rows.Select(r => r.TargetPlayerId));
        Assert.Equal([3, 7, 8], rows.Take(3).Select(r => r.CastInputs!.Value.GetProperty("dice_roll").GetInt32()));
        Assert.All(rows, r => Assert.False(r.TargetPending));
        Assert.Equal(["TABLE", "TABLE", "TABLE", "ALL_OTHER_PLAYERS", "ALL_OTHER_PLAYERS"], rows.Select(r => r.TargetRole));
        // Drizzle lasts two rounds, so each of its rows leaves an effect hung off the placeholder; Scalding Pour has none.
        var effects = writes.OfType<InsertActiveEffect>().ToList();
        Assert.Equal(["p-a", "p-b", "p-c"], effects.Select(e => e.TargetPlayerId));
        Assert.All(effects, e => Assert.Equal((drizzle.Id, (int?)2, "p-b"), (e.SourceCastId, e.RoundsRemaining, e.CasterId)));

        // One instance only: the compelled cast's own placeholders.
        Assert.Equal(2, ActiveEffectPersistence.FanOut(s, [], Round, scaldingInstance, new NoDiceRoller()).OfType<InsertSpellCast>().Count());
    }

    // ---- Brewmageddon: _fix_compelled_set and the forfeits

    private static readonly Guid BmInstance = Guid.NewGuid();

    private static SpellCastRow Compel(string caster = "p-c", string? inputs = null) =>
        Cast(Round, caster, null, "compel_cast", instance: BmInstance, role: "TABLE", inputs: inputs);

    [Fact]
    public void The_compelled_set_lists_each_non_excluded_holders_card_and_forfeits_what_has_no_target_in_turn()
    {
        var detox = Guid.NewGuid();
        var genie = Guid.NewGuid();
        var heist = Guid.NewGuid();
        var compel = Compel("p-b");
        var s = Snapshot("closed", casts: [compel], deck:
        [
            new(detox, GreaterDetox.Id, "held", "p-a"),
            new(genie, Genie.Id, "held", "p-b"),
            new(heist, Heist.Id, "held", "p-c"),
            new(BmInstance, Brewmageddon.Id, "in_deck", null),
        ]);

        var writes = Compelled.FixSet(s, Round);

        var set = Assert.IsType<SetCompelledSet>(writes[0]);
        Assert.Equal(
            $$"""{"compelled":[{"player_id":"p-a","card_instance_id":"{{detox}}","casting_time":"A"},{"player_id":"p-b","card_instance_id":"{{genie}}","casting_time":"A"},{"player_id":"p-c","card_instance_id":"{{heist}}","casting_time":"A"}]}""",
            set.CompelledJson);
        // Nothing rare or epic is live, nothing Genie could name is in the deck, and once both are back in
        // the deck nobody holds a card for the Heist.
        var forfeits = writes.Skip(1).Cast<ForfeitCompelledCard>().ToList();
        Assert.Equal(3, forfeits.Count);
        Assert.All(forfeits, f => Assert.NotEqual(Guid.Empty, f.CastId));
        Assert.Equal(
        [
            (Round, "p-a", detox, (string?)"A", compel.Id, "no_legal_target"),
            (Round, "p-b", genie, (string?)"A", compel.Id, "no_legal_target"),
            (Round, "p-c", heist, (string?)"A", compel.Id, "no_legal_target"),
        ], forfeits.Select(f => (f.RoundId, f.PlayerId, f.InstanceId, f.CastingTime, f.CompelledBy, f.Reason)));
    }

    [Fact]
    public void Each_card_kind_has_its_own_legal_target_check()
    {
        var instance = Guid.NewGuid();
        bool Legal(SpellCardRow card, RoundSnapshot? over = null, string[]? excluded = null)
        {
            var s = over ?? Snapshot("closed", excluded: excluded, inDeck: [Yorkshire.Id]);
            s = s with { DeckInstances = [.. s.DeckInstances, new(instance, card.Id, "held", "p-a")] };
            return Compelled.HasLegalTarget(s, Round, "p-a", instance, s.InDeck.ToHashSet());
        }

        Assert.True(Legal(Stir));
        Assert.False(Legal(Stir, excluded: ["p-c"]));
        Assert.True(Legal(Genie));
        Assert.False(Legal(Genie, Snapshot("closed")));
        Assert.False(Legal(Heist));
        Assert.True(Legal(Heist, Snapshot("closed", deck: [new(Guid.NewGuid(), Yorkshire.Id, "held", "p-b")])));
        Assert.False(Legal(LesserDetox));
        var leech = Cast(PrevRound, "p-b", "p-c", "persistent_modifier_transfer");
        var common = Snapshot("closed", casts: [leech], effects: [Effect(Room, leech, Yorkshire, 3)]);
        Assert.True(Legal(LesserDetox, common));
        Assert.False(Legal(GreaterDetox, common));
        Assert.True(Legal(Yorkshire));
        Assert.False(Legal(Yorkshire, excluded: ["p-b", "p-c"]));
        // Reactions: a CARD reaction needs another player's cast that is not a forfeit or a Courage Token spend.
        Assert.False(Legal(Tantrum, Snapshot("closed", casts: [Cast(Round, "p-a", "p-b", "forced_reroll"), Cast(Round, "p-b", "p-b", "forfeit")])));
        Assert.True(Legal(Tantrum, Snapshot("closed", casts: [Cast(Round, "p-b", "p-c", "forced_reroll")])));
        Assert.True(Legal(Sugars));
        // An instance SQL could not find forfeits nothing.
        Assert.True(Compelled.HasLegalTarget(Snapshot("closed"), Round, "p-a", Guid.NewGuid(), new HashSet<Guid>()));
    }

    [Fact]
    public void Untargetable_reactions_forfeit_when_the_window_opens_and_a_forfeit_needs_an_owed_card()
    {
        var tantrum = Guid.NewGuid();
        var sugars = Guid.NewGuid();
        var compel = Compel("p-a",
            $$"""{"compelled": [{"player_id": "p-a", "card_instance_id": "{{tantrum}}", "casting_time": "R"}, {"player_id": "p-b", "card_instance_id": "{{sugars}}", "casting_time": "R"}]}""");
        var s = Snapshot("closed", casts: [compel], deck: [new(tantrum, Tantrum.Id, "held", "p-a"), new(sugars, Sugars.Id, "held", "p-b")]);

        var castId1 = Guid.NewGuid();
        var castId2 = Guid.NewGuid();
        Assert.Equal([new ForfeitCompelledCard(castId1, Round, "p-a", tantrum, "R", compel.Id, "no_legal_target")], Compelled.ForfeitUntargetableReactions(s, Round, () => castId1));
        Assert.Equal([new ForfeitCompelledCard(castId2, Round, "p-b", sugars, "R", compel.Id, "excluded")], Compelled.Forfeit(s, Round, "p-b", "excluded", () => castId2));
        Assert.Empty(Compelled.Forfeit(s, Round, "p-c", "excluded"));
        // A negated Brewmageddon compels nobody.
        Assert.Empty(Compelled.FixSet(s with { SpellCasts = [compel with { Negated = true }] }, Round));
    }

    [Fact]
    public void Closing_a_round_with_a_Brewmageddon_fixes_the_compelled_set_in_one_pass()
    {
        var plain = RoundLifecycle.Close(Snapshot(), Round, "p-a", new NoDiceRoller());
        Assert.Equal([new CloseRound(Round)], plain.Writes);

        var brewmageddon = RoundLifecycle.Close(Snapshot(casts: [Compel()]), Round, "p-a", new NoDiceRoller());
        Assert.Equal(new CloseRound(Round), brewmageddon.Writes[0]);
        Assert.Contains(brewmageddon.Writes, w => w is SetCompelledSet);
    }

    // ---- _rr_scrap_round

    [Fact]
    public void Replay_scrap_writes_in_SQLs_order_keeps_a_negative_roll_ward_holders_roll_and_recomputes_the_cache()
    {
        var loot = Guid.NewGuid();
        var held = Guid.NewGuid();
        var kettle = Cast(Round, "p-c", "p-c", "ward", KettleWard);
        var heist = Cast(Round, "p-a", "p-b", "card_heist", inputs: $$"""{"stolen_instance_id": "{{loot}}", "heist_moved": true}""");
        var chainge = Cast(Round, "p-a", "p-b", "persistent_modifier_transfer", """{"delta": -2}""");
        var earlier = Cast(PrevRound, "p-c", "p-a", "persistent_modifier_transfer", """{"delta": 4}""");
        var round = new RoundRow(Round, Room, "p-a", "resolved", Now, Now, Now, "p-b", 3, 1, 2, 0, [], null, null, null);
        var s = Snapshot(round: round, casts: [kettle, heist, chainge, earlier, Cast(Round, "p-c", null, "round_replay", role: "TABLE")],
            effects: [Effect(Room, kettle, Kettle, 5)],
            deck: [new(loot, Yorkshire.Id, "held", "p-a"), new(held, Stir.Id, "held", "p-b")],
            adjustments: [new(Guid.NewGuid(), Room, "p-c", "p-a", -1, "fix", Now)]);

        var writes = ReplayScrap.Scrap(s, Round);

        Assert.Equal(
        [
            new AppendScrappedGeneration(Round), new MarkReplayScrapped(Round),
            // The victim holds a card already, so the loot goes back to their keep-or-swap slot.
            new ReturnHeistedCard(loot, "p-a", "pending_swap", "p-b"),
            new UnendEffects(Round), new DeleteScrappedCasts(Round), new DetachReplayCastWindow(Round),
        ], writes.Take(6));
        Assert.Equal(["p-c"], Assert.IsType<DeleteScrappedRolls>(writes[6]).FrozenRollers);
        Assert.Equal(["p-c"], Assert.IsType<ResetRoundForReplay>(writes[^4]).FrozenRollers);
        // p-a brewed the previous round (gain 1); p-b's brew of this one is backed out; p-c keeps the earlier
        // transfer and the adjustment. This round's transfer is gone with its casts.
        Assert.Equal(
        [
            new SetRoomPlayerModifier(Room, "p-a", 5),
            new SetRoomPlayerModifier(Room, "p-b", 0),
            new SetRoomPlayerModifier(Room, "p-c", -1),
        ], writes.TakeLast(3));

        Assert.Throws<InvalidOperationException>(() => ReplayScrap.Scrap(Snapshot("closed"), Round));
    }
}
