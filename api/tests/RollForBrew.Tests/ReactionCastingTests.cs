using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests;

/// <summary>Seam 1 for #559: what a Reaction cast and a keep-or-swap decide, without a database.
/// The same rules run against real Postgres, the bridge included, in <see cref="ReactionCastHttpTests"/>.</summary>
public class ReactionCastingTests
{
    private static readonly Guid Room = Guid.NewGuid();
    private static readonly Guid Round = Guid.NewGuid();
    private static readonly Guid Window = Guid.NewGuid();
    private static readonly Guid Instance = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly OpenWindow Open = new(Window, 0);

    private static readonly SpellCardRow BrewtalSwap = Card("Brew-tal Swap", "OPPONENT", tier: "rare");
    private static readonly SpellCardRow SavingSteep = Card("Saving Steep", "CARD", tier: "rare");
    private static readonly SpellCardRow Tannin = Card("Tannin Tantrum", "CARD");
    private static readonly SpellCardRow Deflect = Card("Deflect", "CARD");
    private static readonly SpellCardRow Apprentice = Card("Saucerer's Apprentice", "CARD", tier: "epic");
    private static readonly SpellCardRow Boomerang = Card("Brew-merang", "CARD", tier: "rare");
    private static readonly SpellCardRow TeaTally = Card("Tea-tally Spent", "SELF");
    private static readonly SpellCardRow TableDice = Card("Table Dice", "TABLE");
    private static readonly SpellCardRow WildR = Card("Wild Reaction", "WILD");
    private static readonly SpellCardRow Action = Card("Yorkshire Terror", "OPPONENT", castingTime: "A");
    private static readonly SpellCardRow Victim = Card("Victim Card", "OPPONENT", castingTime: "A", tier: "common");
    private static readonly SpellCardRow Holder = Card("Held Reaction", "TABLE");

    private static readonly SpellCardRow[] Cards = [BrewtalSwap, SavingSteep, Tannin, Deflect, Apprentice, Boomerang, TeaTally, TableDice, WildR, Action, Victim, Holder];

    private static readonly SpellCardEffectRow[] Effects =
    [
        Effect(SavingSteep, "TARGET", "contested_negate", """{"dc": 10, "backfire": true}"""),
        Effect(Tannin, "TARGET", "contested_negate", "{}"),
        Effect(Deflect, "TARGET", "redirect", "{}"),
        Effect(TableDice, "TABLE", "dice_modifier", """{"dice": "1d4"}"""),
        Effect(Action, "TARGET", "forced_reroll", "{}"),
    ];

    private static SpellCardRow Card(string name, string target, string castingTime = "R", string tier = "common") =>
        new(Guid.NewGuid(), name, castingTime, target, tier, "", null, null);

    private static SpellCardEffectRow Effect(SpellCardRow card, string role, string kind, string ep) =>
        new(Guid.NewGuid(), card.Id, role, kind, JsonDocument.Parse(ep).RootElement, 1);

    private static JsonElement? J(string json) => JsonDocument.Parse(json).RootElement;

    private static readonly Guid VictimInstance = Guid.NewGuid();

    /// <summary>p-b's Action cast in this round, at seq 10 and 11: a disadvantage and a 2d4 die.</summary>
    private static readonly SpellCastRow VictimCast = new(Guid.NewGuid(), Round, "p-b", VictimInstance, "p-a", false, "disadvantage",
        J("{}"), null, Now, null, false, 10, "TARGET", null, null, null, null, 0, null);
    private static readonly SpellCastRow VictimDie = VictimCast with { Id = Guid.NewGuid(), EffectKind = "dice_modifier", EffectParams = J("""{"dice": "2d4"}"""), Seq = 11 };

    private static RoundSnapshot Snapshot(
        IEnumerable<SpellCastRow>? casts = null, IEnumerable<DeckInstanceRow>? deck = null, int casterModifier = 0, int generation = 0)
    {
        string[] players = ["p-a", "p-b", "p-c"];
        return new RoundSnapshot(
            Room, Now, [new RoomRow(Room, false)],
            [new RoundRow(Round, Room, "p-a", "closed", Now, null, Now, null, null, 0, 0, generation, [], null, null, null)],
            [.. players.Select(p => new RoundParticipantRow(Round, p, Now, null))],
            [],
            [.. players.Select((p, i) => new RollRow(Round, p, 0, 5 + i, "in_app", 0, Now, null, false, 0))],
            [VictimCast, VictimDie, .. casts ?? []], [],
            [new DeckInstanceRow(VictimInstance, Victim.Id, "in_deck", null), .. deck ?? []],
            Cards, Effects,
            [new RoomPlayerRow(Room, "p-a", casterModifier), new RoomPlayerRow(Room, "p-b", 0), new RoomPlayerRow(Room, "p-c", 0)],
            [], [new ReactionWindowRow(Window, Round, 0, "open", 1, Now, Now)]);
    }

    /// <summary>p-a holds <paramref name="card"/> (a Reaction Source until it is cast).</summary>
    private static (RoundSnapshot S, HeldCard Held) Holding(SpellCardRow card, IEnumerable<DeckInstanceRow>? more = null, IEnumerable<SpellCastRow>? casts = null, int casterModifier = 0) =>
        (Snapshot(casts, [new DeckInstanceRow(Instance, card.Id, "held", "p-a"), .. more ?? []], casterModifier), new HeldCard(Instance, card.Id));

    private static Decision<Guid?> Cast(SpellCardRow card, ReactionCastRequest? req = null, IDieRoller? dice = null,
        IEnumerable<DeckInstanceRow>? more = null, IEnumerable<SpellCastRow>? casts = null, int casterModifier = 0)
    {
        var (s, held) = Holding(card, more, casts, casterModifier);
        return ReactionCasting.Cast(s, Round, "p-a", held, Open, req ?? new ReactionCastRequest(), dice ?? new NoDiceRoller());
    }

    private static List<SpellCastRow> Rows(Decision<Guid?> d) => [.. d.Writes.OfType<InsertSpellCast>().Select(w => w.Row)];

    private static string Code(Action act) => Assert.Throws<CommandRefusal>(act).Code;

    /// <summary>Compact JSON with object keys sorted, so a comparison ignores key order (as jsonb does).</summary>
    private static string Canon(JsonElement? j) => j is null ? "null" : Sorted(System.Text.Json.Nodes.JsonNode.Parse(j.Value.GetRawText()))?.ToJsonString() ?? "null";

    private static System.Text.Json.Nodes.JsonNode? Sorted(System.Text.Json.Nodes.JsonNode? n) => n switch
    {
        System.Text.Json.Nodes.JsonObject o => new System.Text.Json.Nodes.JsonObject(
            o.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, Sorted(kv.Value)))),
        System.Text.Json.Nodes.JsonArray a => new System.Text.Json.Nodes.JsonArray([.. a.Select(Sorted)]),
        _ => n?.DeepClone(),
    };

    // ---- Brew-tal Swap (#318)

    [Fact]
    public void Brew_tal_Swap_emits_a_swap_roll_pair_transform_cast_over_caster_and_target()
    {
        var d = Cast(BrewtalSwap, new ReactionCastRequest("p-b"));

        Assert.Equal(new ReturnCardToDeck(Instance), d.Writes[0]);
        var row = Assert.Single(Rows(d));
        Assert.Equal(("roll_pair_transform", "p-b", "TARGET", Window, "p-a", Instance),
            (row.EffectKind, row.TargetPlayerId, row.TargetRole, row.ReactionWindowId, row.CasterId, row.CardInstanceId));
        Assert.Equal("""{"op":"swap"}""", Canon(row.EffectParams));
        Assert.Equal("""{"pair":["p-a","p-b"]}""", Canon(row.CastInputs));
        Assert.Equal(row.Id, d.Result);
        // The caster was the only Reaction Source, so the poll bumps and the window closes.
        Assert.Contains(new BumpReactionPoll(Window), d.Writes);
        Assert.Contains(new CloseReactionWindow(Window), d.Writes);
        var finish = Assert.IsType<Bridge>(d.Writes[^1]);
        Assert.Equal("_rr_finish_compelled_cast", finish.Function);
        Assert.Equal<object?>([Round, "p-a", Instance, row.Id], finish.Args);
        Assert.Equal("room-changed", Assert.Single(d.Events).Name);
    }

    [Fact]
    public void Brew_tal_Swap_needs_an_opponent_who_is_in_the_round()
    {
        Assert.Equal("invalid_cast_target", Code(() => Cast(BrewtalSwap)));
        Assert.Equal("invalid_cast_target", Code(() => Cast(BrewtalSwap, new ReactionCastRequest("p-a"))));
        Assert.Equal("invalid_cast_target", Code(() => Cast(BrewtalSwap, new ReactionCastRequest("p-z"))));
    }

    // ---- entry checks

    [Fact]
    public void The_entry_checks_refuse_with_their_codes()
    {
        var (s, held) = Holding(BrewtalSwap);
        Assert.Equal("no_open_reaction_window", Code(() => ReactionCasting.Cast(s, Round, "p-a", held, null, new("p-b"), new NoDiceRoller())));
        Assert.Equal("no_open_reaction_window", Code(() => ReactionCasting.Cast(null, Round, "p-a", held, Open, new("p-b"), new NoDiceRoller())));
        Assert.Equal("not_round_participant", Code(() => ReactionCasting.Cast(s, Round, "p-z", held, Open, new("p-b"), new NoDiceRoller())));
        Assert.Equal("no_held_card", Code(() => ReactionCasting.Cast(s, Round, "p-a", null, Open, new("p-b"), new NoDiceRoller())));
        Assert.Equal("not_a_reaction_card", Code(() => Cast(Action, new ReactionCastRequest("p-b"))));
        Assert.Equal("invalid_cast_target", Code(() => Cast(SavingSteep)));
        Assert.Equal("target_cast_not_found", Code(() => Cast(SavingSteep, new ReactionCastRequest(TargetCastId: Guid.NewGuid()))));
        Assert.Equal("target_not_castable_as_reaction", Code(() => Cast(WildR)));
    }

    [Fact]
    public void A_spend_is_invisible_to_card_targeting_Reactions()
    {
        // #439: a Courage Token spend carries courage_token_cast_id and is not a card.
        var spend = VictimCast with { Id = Guid.NewGuid(), EffectKind = "dice_modifier", Seq = 12, CastInputs = J($$"""{"courage_token_cast_id": "{{Guid.NewGuid()}}"}""") };
        Assert.Equal("target_cast_not_found", Code(() => Cast(SavingSteep, new ReactionCastRequest(TargetCastId: spend.Id), casts: [spend])));
        Assert.Equal("target_cast_not_found", Code(() => Cast(Boomerang, new ReactionCastRequest(TargetCastId: spend.Id), casts: [spend])));
    }

    // ---- contested negate, backfire, redirect

    [Fact]
    public void A_counter_that_meets_its_DC_negates_the_target_cast_provisionally()
    {
        var d = Cast(SavingSteep, new ReactionCastRequest(TargetCastId: VictimCast.Id), new ScriptedDieRoller(10));

        var row = Assert.Single(Rows(d));
        Assert.Equal(("contested_negate", (string?)null, VictimCast.Id), (row.EffectKind, row.TargetPlayerId, row.ParentCastId));
        Assert.Equal("""{"dc":10,"dc_d20":10}""", Canon(row.CastInputs));
        Assert.Contains(new MarkCastNegated(VictimCast.Id), d.Writes);
    }

    [Fact]
    public void A_counter_below_its_DC_negates_nothing_and_with_no_DC_uses_the_victim_tier_default()
    {
        var miss = Cast(SavingSteep, new ReactionCastRequest(TargetCastId: VictimCast.Id), new ScriptedDieRoller(9));
        Assert.DoesNotContain(miss.Writes, w => w is MarkCastNegated);

        // Tannin Tantrum omits dc: the victim is common, so the DC is 2.
        var hit = Cast(Tannin, new ReactionCastRequest(TargetCastId: VictimCast.Id), new ScriptedDieRoller(2));
        Assert.Equal("""{"dc":2,"dc_d20":2}""", Canon(Assert.Single(Rows(hit)).CastInputs));
        Assert.Contains(new MarkCastNegated(VictimCast.Id), hit.Writes);
    }

    [Fact]
    public void A_natural_1_on_a_backfire_counter_records_every_draw_the_re_application_needs()
    {
        // The d20, then the disadvantage's two extra d20s, then the victim die's 2d4.
        var dice = new ScriptedDieRoller(1, 7, 13, 3, 4);
        var d = Cast(SavingSteep, new ReactionCastRequest(TargetCastId: VictimCast.Id), dice);

        var row = Assert.Single(Rows(d));
        Assert.Equal(
            $$"""{"backfire":{"dice_rolls":{"{{VictimDie.Id}}":7},"transforms":[{"extra_dice":[7,13],"kind":"disadvantage","order":1}]},"dc":10,"dc_d20":1}""",
            Canon(row.CastInputs));
        Assert.Equal(0, dice.Remaining);
        Assert.DoesNotContain(d.Writes, w => w is MarkCastNegated);

        // Tannin Tantrum has no backfire: a natural 1 just fails.
        var plain = Cast(Tannin, new ReactionCastRequest(TargetCastId: VictimCast.Id), new ScriptedDieRoller(1));
        Assert.Equal("""{"dc":2,"dc_d20":1}""", Canon(Assert.Single(Rows(plain)).CastInputs));
    }

    [Fact]
    public void A_redirect_records_nothing_of_its_own_and_points_the_target_cast_at_itself()
    {
        var d = Cast(Deflect, new ReactionCastRequest(TargetCastId: VictimCast.Id));
        var row = Assert.Single(Rows(d));
        Assert.Equal("{}", Canon(row.CastInputs));
        Assert.Contains(new SetCastRedirectedTo(VictimCast.Id, row.Id), d.Writes);
    }

    // ---- table fan-out

    [Fact]
    public void A_table_wide_Reaction_die_fans_out_over_every_participant_and_rolls_now()
    {
        var d = Cast(TableDice, dice: new ScriptedDieRoller(1, 2, 3));
        var rows = Rows(d);
        Assert.Equal(["p-a", "p-b", "p-c"], rows.Select(r => r.TargetPlayerId));
        Assert.Equal(["""{"dice_roll":1}""", """{"dice_roll":2}""", """{"dice_roll":3}"""], rows.Select(r => Canon(r.CastInputs)));
        Assert.All(rows, r => Assert.Equal(("TABLE", "dice_modifier", Window), (r.TargetRole, r.EffectKind, r.ReactionWindowId!.Value)));
        Assert.Equal(rows[0].Id, d.Result);
    }

    // ---- Effect Invocation (#316)

    [Fact]
    public void Brew_merang_seizes_another_players_cast_with_one_invoking_row()
    {
        var d = Cast(Boomerang, new ReactionCastRequest(TargetCastId: VictimCast.Id));
        var row = Assert.Single(Rows(d));
        Assert.Equal(((string?)null, "CARD", VictimCast.Id, (string?)null), (row.EffectKind, row.TargetRole, row.ParentCastId, row.TargetPlayerId));
        Assert.Equal($$"""{"seized_cast_id":"{{VictimCast.Id}}"}""", Canon(row.CastInputs));
    }

    [Fact]
    public void Invocation_refuses_your_own_cast_for_Brew_merang_and_another_invocation_for_both()
    {
        var mine = VictimCast with { Id = Guid.NewGuid(), CasterId = "p-a", Seq = 20 };
        Assert.Equal("invalid_invocation", Code(() => Cast(Boomerang, new ReactionCastRequest(TargetCastId: mine.Id), casts: [mine])));

        var otherInstance = Guid.NewGuid();
        var invocation = VictimCast with { Id = Guid.NewGuid(), CardInstanceId = otherInstance, EffectKind = null, Seq = 21 };
        var deck = new DeckInstanceRow(otherInstance, Apprentice.Id, "in_deck", null);
        Assert.Equal("invalid_invocation", Code(() => Cast(Boomerang, new ReactionCastRequest(TargetCastId: invocation.Id), more: [deck], casts: [invocation])));
        Assert.Equal("invalid_invocation", Code(() => Cast(Apprentice, new ReactionCastRequest(TargetCastId: invocation.Id), more: [deck], casts: [invocation])));
    }

    [Fact]
    public void Saucerers_Apprentice_draws_every_copy_RNG_now_keyed_by_the_copied_row()
    {
        // p-a's Layer-0 roll is 5. The disadvantage copy draws a d20 (14), the die copy its 2d4 (2, 3).
        var d = Cast(Apprentice, new ReactionCastRequest(TargetCastId: VictimCast.Id), new ScriptedDieRoller(14, 2, 3));
        var row = Assert.Single(Rows(d));
        Assert.Equal(VictimCast.Id, row.ParentCastId);
        Assert.Equal(
            Canon(J("{\"copied_cast_id\":\"" + VictimCast.Id + "\",\"copy_inputs\":{\"by_cast\":{\"" + VictimCast.Id + "\":{\"roll_transform\":{\"dice\":[5,14],\"kind\":\"disadvantage\",\"order\":1,\"players\":[{\"after\":5,\"before\":5,\"player_id\":\"p-a\"}]}},\"" + VictimDie.Id + "\":{\"dice_roll\":5}}}}")),
            Canon(row.CastInputs));
    }

    // ---- Tea-tally Spent (#342)

    [Fact]
    public void Tea_tally_Spent_spends_a_clamped_amount_for_good_and_adds_it_to_this_round()
    {
        var d = Cast(TeaTally, new ReactionCastRequest(SpendAmount: 9), casterModifier: 3);
        var rows = Rows(d);
        Assert.Equal(2, rows.Count);
        Assert.Equal(("persistent_modifier_spend", """{"delta":-3}""", """{"spend_amount":3}""", "p-a"),
            (rows[0].EffectKind, Canon(rows[0].EffectParams), Canon(rows[0].CastInputs), rows[0].TargetPlayerId));
        Assert.Equal(("flat_modifier", """{"delta":3}""", (Guid?)rows[0].Id),
            (rows[1].EffectKind, Canon(rows[1].EffectParams), rows[1].SourceCastId));
        Assert.Equal(rows[0].Id, d.Result);
    }

    [Fact]
    public void Tea_tally_Spent_needs_an_amount_and_a_modifier_to_spend()
    {
        Assert.Equal("spend_amount_required", Code(() => Cast(TeaTally, casterModifier: 3)));
        Assert.Equal("no_modifier_to_spend", Code(() => Cast(TeaTally, new ReactionCastRequest(SpendAmount: 1))));
    }

    // ---- the chaining poll

    [Fact]
    public void Another_Reaction_Source_keeps_the_window_open_with_a_new_poll_round()
    {
        var other = new DeckInstanceRow(Guid.NewGuid(), Holder.Id, "held", "p-c");
        var d = Cast(BrewtalSwap, new ReactionCastRequest("p-b"), more: [other]);
        Assert.Contains(new BumpReactionPoll(Window), d.Writes);
        Assert.DoesNotContain(d.Writes, w => w is CloseReactionWindow);
    }

    // ---- resolve_card_swap

    private static readonly Guid Pending = Guid.NewGuid();

    [Fact]
    public void Keeping_the_new_card_returns_the_held_one_and_holds_the_pending_one()
    {
        var s = Snapshot(deck: [new DeckInstanceRow(Instance, Holder.Id, "held", "p-a"), new DeckInstanceRow(Pending, Holder.Id, "pending_swap", "p-a")]);
        var d = ReactionCasting.ResolveCardSwap(s, Round, keepNew: true, Instance, Pending, Open);
        Assert.Equal<Write>([new ReturnCardToDeck(Instance), new HoldPendingCard(Pending)], d.Writes);
        Assert.Null(d.Result);
        Assert.Equal("room-changed", Assert.Single(d.Events).Name);
    }

    [Fact]
    public void Swapping_away_the_last_Reaction_card_closes_the_window()
    {
        // p-a holds a Reaction card and is offered an Action one: keeping the new card leaves no Reaction Source.
        var s = Snapshot(deck: [new DeckInstanceRow(Instance, Holder.Id, "held", "p-a"), new DeckInstanceRow(Pending, Action.Id, "pending_swap", "p-a")]);
        var d = ReactionCasting.ResolveCardSwap(s, Round, keepNew: true, Instance, Pending, Open);
        Assert.Equal<Write>([new ReturnCardToDeck(Instance), new HoldPendingCard(Pending), new CloseReactionWindow(Window)], d.Writes);
        Assert.Equal(Round, d.Result);

        // Keeping the old card keeps the Reaction Source, so the window stays open.
        var keep = ReactionCasting.ResolveCardSwap(s, Round, keepNew: false, Instance, Pending, Open);
        Assert.Equal<Write>([new ReturnCardToDeck(Pending)], keep.Writes);
        Assert.Null(keep.Result);
    }

    [Fact]
    public void A_swap_with_no_live_round_or_no_open_window_only_changes_the_hand()
    {
        Assert.Equal<Write>([new ReturnCardToDeck(Pending)], ReactionCasting.ResolveCardSwap(null, null, false, null, Pending, null).Writes);
        Assert.Equal<Write>([new HoldPendingCard(Pending)], ReactionCasting.ResolveCardSwap(null, null, true, null, Pending, null).Writes);
        var s = Snapshot(deck: [new DeckInstanceRow(Pending, Action.Id, "pending_swap", "p-a")]);
        Assert.Null(ReactionCasting.ResolveCardSwap(s, Round, true, null, Pending, null).Result);
    }

    [Fact]
    public void A_swap_with_no_pending_decision_is_refused()
    {
        Assert.Equal("no_pending_swap_decision", Code(() => ReactionCasting.ResolveCardSwap(null, null, true, Instance, null, null)));
    }
}
