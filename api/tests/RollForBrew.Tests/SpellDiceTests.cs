using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests;

/// <summary>Seam 1 for #556: what rolling or entering a Pending Spell Die, the Tea Party Revolt
/// pick and a Courage Token spend decide, without a database. The same rules run against real
/// Postgres, the bridge included, in <see cref="SpellDiceHttpTests"/>.</summary>
public class SpellDiceTests
{
    private static readonly Guid Room = Guid.NewGuid();
    private static readonly Guid Round = Guid.NewGuid();
    private static readonly Guid PrevRound = Guid.NewGuid();
    private static readonly Guid Window = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly SpellCardRow Revolt = new(Guid.NewGuid(), "Tea Party Revolt", "A", "SELF", "rare", "", null, null);
    private static readonly SpellCardRow Courage = new(Guid.NewGuid(), "Liquid Courage", "A", "OPPONENT", "rare", "", null, null);
    private static readonly string[] Players = ["p-a", "p-b", "p-c"];

    private static JsonElement? J(string json) => JsonDocument.Parse(json).RootElement;

    private static string Code(Action act) => Assert.Throws<CommandRefusal>(act).Code;

    private static RoundSnapshot Snapshot(
        string status = "closed", IEnumerable<SpellCastRow>? casts = null, IEnumerable<RollRow>? rolls = null,
        IEnumerable<ActiveEffectRow>? effects = null, IEnumerable<string>? excluded = null)
    {
        var gone = (excluded ?? []).ToHashSet();
        return new RoundSnapshot(
            Room, Now, [new RoomRow(Room, false)],
            [
                new RoundRow(PrevRound, Room, "p-a", "resolved", Now.AddHours(-2), Now.AddHours(-1), Now.AddHours(-2), "p-a", 1, 0, 0, 0, [], null, null, null),
                new RoundRow(Round, Room, "p-a", status, Now, null, Now, null, null, 0, 0, 0, [], null, null, null),
            ],
            [
                .. Players.Select(p => new RoundParticipantRow(Round, p, Now, gone.Contains(p) ? Now : null)),
                .. Players.Select(p => new RoundParticipantRow(PrevRound, p, Now, null)),
            ],
            [], [.. rolls ?? []], [.. casts ?? []], [.. effects ?? []], [], [Revolt, Courage], [],
            [.. Players.Select(p => new RoomPlayerRow(Room, p, 0))], [],
            [new ReactionWindowRow(Window, Round, 0, "open")]);
    }

    private static SpellCastRow Die(string? target, string inputs = "{}", string dice = "2d4", string kind = "dice_modifier", Guid? round = null) =>
        new(Guid.NewGuid(), round ?? Round, "p-c", Guid.NewGuid(), target, false, kind, J($$"""{"dice": "{{dice}}", "sign": 1}"""), null, Now,
            null, false, 1, "TARGET", J(inputs), null, null, null, 0, null);

    private static RollRow Roll(string player, int value) => new(Round, player, 0, value, "app", 0, Now, null, false, 0);

    private static RollRow[] AllRolled(int a = 9, int b = 4, int c = 15) => [Roll("p-a", a), Roll("p-b", b), Roll("p-c", c)];

    // ---- resolve_pending_spell_die_in_app / _manual

    [Fact]
    public void Rolling_a_pending_die_records_the_raw_total_and_returns_it()
    {
        var die = Die("p-b");
        var dice = new ScriptedDieRoller(3, 4);

        var d = SpellDice.Roll(Snapshot(casts: [die]), Round, die.Id, "p-b", dice);

        Assert.Equal(7, d.Result);
        Assert.Equal([4, 4], dice.Requests);
        Assert.Equal(new SetCastDiceRoll(die.Id, 7), Assert.Single(d.Writes));
        Assert.Equal("room-changed", Assert.Single(d.Events).Name);
    }

    [Fact]
    public void Entering_a_pending_die_takes_any_total_the_dice_can_show()
    {
        var die = Die("p-b");
        var s = Snapshot(casts: [die]);

        Assert.Equal(new SetCastDiceRoll(die.Id, 2), Assert.Single(SpellDice.Enter(s, Round, die.Id, "p-b", 2).Writes));
        Assert.Equal(new SetCastDiceRoll(die.Id, 8), Assert.Single(SpellDice.Enter(s, Round, die.Id, "p-b", 8).Writes));
        foreach (var bad in new int?[] { 1, 9, null })
        {
            var e = Assert.Throws<CommandRefusal>(() => SpellDice.Enter(s, Round, die.Id, "p-b", bad));
            Assert.Equal(("die_value_out_of_range", "resolve_pending_spell_die_manual: value must be between 2 and 8"), (e.Code, e.Message));
        }
    }

    [Fact]
    public void Only_the_affected_player_resolves_a_die_and_only_while_it_is_pending()
    {
        var die = Die("p-b");
        var rolled = Die("p-b", """{"dice_roll": 5}""");
        var flat = Die("p-b", kind: "flat_modifier");
        var elsewhere = Die("p-b", round: PrevRound);
        var s = Snapshot(casts: [die, rolled, flat, elsewhere]);

        Assert.Equal("not_die_target", Code(() => SpellDice.Roll(s, Round, die.Id, "p-c", new NoDiceRoller())));
        Assert.Equal("no_pending_spell_die", Code(() => SpellDice.Roll(s, Round, rolled.Id, "p-b", new NoDiceRoller())));
        Assert.Equal("no_pending_spell_die", Code(() => SpellDice.Enter(s, Round, flat.Id, "p-b", 3)));
        Assert.Equal("cast_not_found", Code(() => SpellDice.Enter(s, Round, elsewhere.Id, "p-b", 3)));
        Assert.Equal("cast_not_found", Code(() => SpellDice.Roll(s, Round, Guid.NewGuid(), "p-b", new NoDiceRoller())));
        Assert.Equal("cast_not_found", Code(() => SpellDice.Roll(null, Round, die.Id, "p-b", new NoDiceRoller())));
    }

    [Fact]
    public void A_die_with_no_target_passes_the_affected_player_check_as_it_did_in_SQL()
    {
        var placeholder = Die(null);
        Assert.Single(SpellDice.Enter(Snapshot(casts: [placeholder]), Round, placeholder.Id, "p-a", 4).Writes);
    }

    [Fact]
    public void Layer_0_stays_incomplete_until_the_pending_die_is_rolled()
    {
        // spell-cards-compound.test.ts (parity audit row for #556).
        var die = Die("p-b");
        var before = LayerReadiness.Of(Snapshot(casts: [die], rolls: AllRolled()), Round, 0);
        Assert.False(before.IsComplete);
        Assert.Contains(before.Holds, h => h.Kind == LayerHoldKind.PendingDie);

        var write = (SetCastDiceRoll)Assert.Single(SpellDice.Roll(Snapshot(casts: [die]), Round, die.Id, "p-b", new ScriptedDieRoller(1, 2)).Writes);
        var after = LayerReadiness.Of(Snapshot(casts: [die with { CastInputs = J($$"""{"dice_roll": {{write.DiceRoll}}}""") }], rolls: AllRolled()), Round, 0);
        Assert.True(after.IsComplete);
    }

    // ---- set_tea_party_revolt_target

    private static SpellCastRow RevoltCast(string inputs = "{}", bool negated = false, string? target = null) =>
        new(Guid.NewGuid(), Round, "p-c", Guid.NewGuid(), target, false, "tea_maker_override",
            J("""{"mode": "chosen", "picker": "lowest_roller"}"""), null, Now, null, negated, 1, "TABLE", J(inputs),
            null, null, null, 0, null);

    [Fact]
    public void The_lowest_roller_picks_and_the_pick_fills_every_outstanding_Revolt()
    {
        var one = RevoltCast();
        var two = RevoltCast();
        var abandoned = RevoltCast("""{"revolt_pick_abandoned": true}""");
        var negated = RevoltCast(negated: true);
        var picked = RevoltCast(target: "p-a");
        var s = Snapshot(casts: [one, two, abandoned, negated, picked], rolls: AllRolled());

        var d = SpellDice.PickRevoltTarget(s, Round, "p-b", "p-c");

        var w = Assert.IsType<PickRevoltTarget>(Assert.Single(d.Writes));
        Assert.Equal([one.Id, two.Id], w.CastIds);
        Assert.Equal(("p-c", "p-b"), (w.TargetPlayerId, w.PickedBy));
        Assert.Equal("room-changed", Assert.Single(d.Events).Name);
    }

    [Fact]
    public void A_tied_lowest_roll_goes_to_the_smallest_player_id()
    {
        var s = Snapshot(casts: [RevoltCast()], rolls: AllRolled(a: 4, b: 4));
        Assert.Equal("not_revolt_picker", Code(() => SpellDice.PickRevoltTarget(s, Round, "p-b", "p-c")));
        Assert.Single(SpellDice.PickRevoltTarget(s, Round, "p-a", "p-c").Writes);
    }

    [Fact]
    public void The_pick_refuses_with_the_SQL_order_of_checks()
    {
        var cast = RevoltCast();
        Assert.Equal("round_not_found", Code(() => SpellDice.PickRevoltTarget(null, Round, "p-b", "p-c")));
        Assert.Equal("round_not_open_for_casting", Code(() => SpellDice.PickRevoltTarget(Snapshot("open", casts: [cast], rolls: AllRolled()), Round, "p-b", "p-c")));
        Assert.Equal("no_revolt_pick_outstanding", Code(() => SpellDice.PickRevoltTarget(Snapshot(rolls: AllRolled()), Round, "p-b", "p-c")));
        Assert.Equal("revolt_picker_not_ready", Code(() => SpellDice.PickRevoltTarget(Snapshot(casts: [cast], rolls: [Roll("p-b", 4)]), Round, "p-b", "p-c")));
        Assert.Equal("not_revolt_picker", Code(() => SpellDice.PickRevoltTarget(Snapshot(casts: [cast], rolls: AllRolled()), Round, "p-a", "p-c")));
        Assert.Equal("invalid_cast_target", Code(() => SpellDice.PickRevoltTarget(Snapshot(casts: [cast], rolls: AllRolled()), Round, "p-b", "p-z")));
    }

    [Fact]
    public void An_excluded_player_neither_holds_up_the_pick_nor_can_be_picked()
    {
        var s = Snapshot(casts: [RevoltCast()], rolls: [Roll("p-a", 9), Roll("p-b", 4)], excluded: ["p-c"]);
        Assert.Equal("invalid_cast_target", Code(() => SpellDice.PickRevoltTarget(s, Round, "p-b", "p-c")));
        Assert.Single(SpellDice.PickRevoltTarget(s, Round, "p-b", "p-a").Writes);
    }

    // ---- spend_courage_token

    private static (SpellCastRow Gift, ActiveEffectRow Token) Token(string recipient, Guid round, DateTimeOffset at, string ep = """{"dice": "1d6"}""")
    {
        var gift = new SpellCastRow(Guid.NewGuid(), round, "p-c", Guid.NewGuid(), recipient, false, "courage_token", J(ep), null, at,
            null, false, 1, "TARGET", null, null, null, null, 0, null);
        var token = new ActiveEffectRow(Guid.NewGuid(), Room, recipient, "p-c", gift.Id, Courage.Id, "courage_token", J(ep)!.Value, null, at, false, null);
        return (gift, token);
    }

    private static readonly OpenWindow Layer0 = new(Window, 0);

    [Fact]
    public void A_spend_writes_a_caster_pending_die_on_the_gifting_card_and_bumps_the_poll()
    {
        var (gift, token) = Token("p-b", PrevRound, Now.AddHours(-2));
        var id = Guid.NewGuid();
        var s = Snapshot(casts: [gift], effects: [token], rolls: AllRolled());

        var d = SpellDice.SpendCourageToken(s, Round, "p-b", Layer0, () => id);

        Assert.Equal(id, d.Result);
        var row = Assert.IsType<InsertSpellCast>(d.Writes[0]).Row;
        Assert.Equal((Round, "p-b", gift.CardInstanceId, "p-b", false, "dice_modifier", "CASTER", (Guid?)Window),
            (row.RoundId, row.CasterId, row.CardInstanceId, row.TargetPlayerId, row.TargetPending, row.EffectKind, row.TargetRole, row.ReactionWindowId));
        Assert.Equal("1d6", ((JsonElement?)row.EffectParams).Text("dice"));
        Assert.Equal(gift.Id.ToString(), row.CastInputs.Text("courage_token_cast_id"));
        Assert.False(row.CastInputs.Has("dice_roll"));
        // _rr_reopen_or_close_reaction_poll in C# (#558): the spend leaves nobody with a Reaction
        // Source, so the poll moves on and the window closes.
        Assert.Equal<Write>([new BumpReactionPoll(Window), new CloseReactionWindow(Window)], d.Writes.Skip(1).ToList());
    }

    [Fact]
    public void A_spend_keeps_the_window_open_while_someone_else_still_has_a_token()
    {
        var (gift, token) = Token("p-b", PrevRound, Now.AddHours(-2));
        var (otherGift, otherToken) = Token("p-c", PrevRound, Now.AddHours(-2));
        var s = Snapshot(casts: [gift, otherGift], effects: [token, otherToken], rolls: AllRolled());

        var d = SpellDice.SpendCourageToken(s, Round, "p-b", Layer0);

        Assert.Equal<Write>([new BumpReactionPoll(Window)], d.Writes.Skip(1).ToList());
    }

    [Fact]
    public void The_recipient_may_spend_a_token_gifted_in_this_round()
    {
        var (gift, token) = Token("p-b", Round, Now);
        var d = SpellDice.SpendCourageToken(Snapshot(casts: [gift], effects: [token], rolls: AllRolled()), Round, "p-b", Layer0);
        Assert.Equal(gift.Id.ToString(), Assert.IsType<InsertSpellCast>(d.Writes[0]).Row.CastInputs.Text("courage_token_cast_id"));
    }

    [Fact]
    public void Two_tokens_are_spent_oldest_first_each_on_its_own()
    {
        var (oldGift, oldToken) = Token("p-b", PrevRound, Now.AddHours(-2));
        var (newGift, newToken) = Token("p-b", PrevRound, Now.AddHours(-1), """{"dice": "1d8"}""");
        var s = Snapshot(casts: [oldGift, newGift], effects: [newToken, oldToken], rolls: AllRolled());

        var first = Assert.IsType<InsertSpellCast>(SpellDice.SpendCourageToken(s, Round, "p-b", Layer0).Writes[0]).Row;
        Assert.Equal(oldGift.Id.ToString(), first.CastInputs.Text("courage_token_cast_id"));

        var after = s with { SpellCasts = [.. s.SpellCasts, first] };
        var second = Assert.IsType<InsertSpellCast>(SpellDice.SpendCourageToken(after, Round, "p-b", Layer0).Writes[0]).Row;
        Assert.Equal((newGift.Id.ToString(), "1d8"), (second.CastInputs.Text("courage_token_cast_id"), ((JsonElement?)second.EffectParams).Text("dice")));

        var spent = after with { SpellCasts = [.. after.SpellCasts, second] };
        Assert.Equal("no_courage_token_play", Code(() => SpellDice.SpendCourageToken(spent, Round, "p-b", Layer0)));
    }

    [Fact]
    public void A_spend_refuses_outside_a_Layer_0_window_without_a_roll_or_without_a_token()
    {
        var (gift, token) = Token("p-b", PrevRound, Now.AddHours(-2));
        var s = Snapshot(casts: [gift], effects: [token], rolls: AllRolled());

        Assert.Equal("no_open_reaction_window", Code(() => SpellDice.SpendCourageToken(s, Round, "p-b", null)));
        Assert.Equal("not_round_participant", Code(() => SpellDice.SpendCourageToken(s, Round, "p-z", Layer0)));
        Assert.Equal("no_courage_token_play", Code(() => SpellDice.SpendCourageToken(s, Round, "p-b", new OpenWindow(Window, 1))));
        Assert.Equal("no_courage_token_play", Code(() => SpellDice.SpendCourageToken(s with { Rolls = [Roll("p-a", 3)] }, Round, "p-b", Layer0)));
        Assert.Equal("no_courage_token_play", Code(() => SpellDice.SpendCourageToken(s, Round, "p-a", Layer0)));
        Assert.Equal("no_courage_token_play", Code(() => SpellDice.SpendCourageToken(s with { SpellCasts = [gift with { Negated = true }] }, Round, "p-b", Layer0)));
    }
}

/// <summary>The domain's own jsonb readers are internal; these are the two the tests need.</summary>
file static class DiceJson
{
    public static bool Has(this JsonElement? j, string key) => j is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(key, out _);

    public static string? Text(this JsonElement? j, string key) =>
        j is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText() : null;
}
