using RollForBrew.Domain;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;
using static RollForBrew.Tests.RolloffRound;

namespace RollForBrew.Tests;

/// <summary>A card with nobody to act on can't be played, and stays in hand (#727).</summary>
public class NoValidTargetTests
{
    private sealed record TestCard(string Name, string Time, string Stamp, string Kind, string Role, string Effect);

    private static readonly TestCard BrewIou = new("Brew IOU", "A", "OPPONENT", "tea_maker_override", "TARGET", """{"mode": "chosen", "creates_brew_debt": true}""");
    private static readonly TestCard PgTipped = new("PG Tipped", "A", "OPPONENT", "tea_maker_override", "TARGET",
        """{"mode": "conditional_chosen", "condition": "target_below_caster", "modifier_gain": 0}""");
    private static readonly TestCard Loaf = new("Loaf of Lipton", "A", "SELF", "tea_maker_override", "CASTER",
        """{"mode": "chosen", "exempt_from_rolling": true, "modifier_gain_multiplier": 2}""");
    private static readonly TestCard Revolt = new("Tea Party Revolt", "A", "TABLE", "tea_maker_override", "TABLE", """{"mode": "chosen", "picker": "lowest_roller"}""");
    private static readonly TestCard LastDrip = new("Last Drip", "A", "TABLE", "tea_maker_override", "TABLE", """{"mode": "prev_round_highest", "modifier_gain": 0}""");
    private static readonly TestCard Yorkshire = new("Yorkshire Terror", "A", "OPPONENT", "forced_reroll", "TARGET", "{}");
    private static readonly TestCard Wild = new("Wild Brew Surge", "A", "WILD", "wild_dispatch", "WILD", "{}");
    private static readonly TestCard MilkFirst = new("Milk First?", "R", "OPPONENT", "forced_reroll", "TARGET", "{}");
    private static readonly TestCard DripTray = new("Drip Tray", "R", "TABLE", "tea_maker_override", "TABLE", """{"mode": "highest_modifier", "no_modifier_gain": true}""");
    private static readonly TestCard LooseLeaf = new("Loose Leaf", "R", "SELF", "named_tea_maker_rolloff", "CASTER", "{}");

    private readonly CardTable _table = new();
    private static readonly Guid Held = Guid.NewGuid();

    private void Earl(string player) =>
        _table.Play("Earl of Earl Grey", player, "brewer_immunity", """{"mode": "earl", "persist": true}""", player, role: "CASTER", reaction: false, lasting: true);

    private void LastCuppa(string player) =>
        _table.Play("The Last Cuppa", player, "brewer_immunity", """{"mode": "last_cuppa", "persist": true, "override_proof": true}""", player, role: "CASTER", reaction: false, lasting: true);

    private void TeaCosy(string player) =>
        _table.Play("Tea Cosy", player, "brewer_immunity", """{"mode": "tea_cosy", "exempt_from_rolling": true}""", player, role: "CASTER", reaction: false, lasting: true, duration: 1);

    private static RoundSnapshot At(RoundSnapshot s, string status, string window) => s with
    {
        Rounds = [.. s.Rounds.Select(r => r.Id == Round ? r with { Status = status } : r)],
        ReactionWindows = status == "open" ? [] : [.. s.Windows.Select(w => w with { Status = window, ClosedAt = null })],
    };

    private static (RoundSnapshot S, SpellCardRow Card) Hold(RoundSnapshot s, TestCard card, string player)
    {
        var row = new SpellCardRow(Guid.NewGuid(), card.Name, card.Time, card.Stamp, "rare", "", null, null);
        return (s with
        {
            SpellCards = [.. s.SpellCards, row],
            SpellCardEffects = [.. s.SpellCardEffects, new SpellCardEffectRow(Guid.NewGuid(), row.Id, card.Role, card.Kind, Json(card.Effect), 1)],
            DeckInstances = [.. s.DeckInstances, new DeckInstanceRow(Held, row.Id, "held", player)],
        }, row);
    }

    /// <summary>The refusal, or null if the card was played.</summary>
    private static string? Play(RoundSnapshot s, TestCard card, string player, string? target = null, IDieRoller? dice = null)
    {
        var reaction = card.Time == "R";
        (s, var row) = Hold(At(s, reaction ? "closed" : "open", "open"), card, player);
        var held = new HeldCard(Held, row.Id);
        return Refused(() => _ = reaction
            ? ReactionCasting.Cast(s, Round, player, held, new ReactionCastRequest(target), dice ?? new NoDiceRoller())
            : SpellCasting.Cast(s, Round, player, held, new CastRequest(target), dice ?? new NoDiceRoller()));
    }

    private static string? Refused(Action act)
    {
        try { act(); return null; }
        catch (RefusalException e) { return e.Refusal.Code; }
    }

    private RoundSnapshot Three(int[]? modifiers = null) => _table.Snapshot([3, 6, 12], modifiers);

    [Fact]
    public void Brew_IOU_and_PG_Tipped_cannot_pick_someone_who_cannot_make_tea()
    {
        LastCuppa("p-b");
        foreach (var card in new[] { BrewIou, PgTipped })
        {
            Assert.Equal("target_cannot_make_tea", Play(Three(), card, "p-a", "p-b"));
            Assert.Null(Play(Three(), card, "p-a", "p-c"));
            Assert.Null(Play(Three(), card, "p-a"));
        }
    }

    [Fact]
    public void They_cannot_be_played_when_nobody_else_can_make_tea()
    {
        LastCuppa("p-b");
        TeaCosy("p-c");
        Assert.Equal("no_valid_target", Play(Three(), BrewIou, "p-a"));
        Assert.Equal("no_valid_target", Play(Three(), PgTipped, "p-a", "p-b"));
        Assert.Null(Play(Three(), Revolt, "p-a")); // The caster can still be chosen.
        LastCuppa("p-a");
        Assert.Equal("no_valid_target", Play(Three(), Revolt, "p-a"));
        Assert.Equal("no_valid_target", Play(Three(), Loaf, "p-a"));
    }

    [Fact]
    public void They_can_be_played_before_anyone_else_joins()
    {
        LastCuppa("p-a");
        var s = Three();
        s = s with { RoundParticipants = [.. s.RoundParticipants.Take(1)] };
        Assert.Null(Play(s, BrewIou, "p-a"));
    }

    [Fact]
    public void The_Earl_can_be_forced_to_make_tea_but_not_by_their_own_card()
    {
        Earl("p-b");
        Assert.Null(Play(Three(), BrewIou, "p-a", "p-b"));
        Assert.Null(Play(Three(), Loaf, "p-a"));
        Assert.Equal("no_valid_target", Play(Three(), Loaf, "p-b"));
        LastCuppa("p-b"); // Immune twice over.
        Assert.Equal("target_cannot_make_tea", Play(Three(), BrewIou, "p-a", "p-b"));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "no_valid_target")]
    public void Last_Drip_needs_a_tea_maker_who_can_make_tea_again(bool immune, string? refusal)
    {
        if (immune) LastCuppa("p-b");
        var s = Three();
        s = s with
        {
            Rounds = [.. s.Rounds, s.Rounds[0] with { Id = Guid.NewGuid(), Status = "resolved", StartedAt = Now.AddHours(-1), BrewerId = "p-b" }],
        };
        Assert.Equal(refusal, Play(s, LastDrip, "p-a"));
    }

    [Fact]
    public void Rerolls_cannot_pick_someone_who_is_not_rolling()
    {
        TeaCosy("p-b");
        foreach (var card in new[] { Yorkshire, MilkFirst })
        {
            Assert.Equal("target_not_rolling", Play(Three(), card, "p-a", "p-b"));
            Assert.Null(Play(Three(), card, "p-a", "p-c"));
        }
        TeaCosy("p-c");
        Assert.Equal("no_valid_target", Play(Three(), MilkFirst, "p-a", "p-b"));
    }

    [Fact]
    public void Drip_Tray_is_blocked_when_the_highest_modifier_cannot_make_tea()
    {
        LastCuppa("p-b");
        Assert.Equal("no_valid_target", Play(Three([0, 5, 2]), DripTray, "p-a"));
        Assert.Null(Play(Three([0, 5, 5]), DripTray, "p-a")); // Tied with someone who can.
        Assert.Null(Play(Three([0, 1, 2]), DripTray, "p-a"));
        _table.Modify("p-c", 6);
        Assert.Null(Play(Three([0, 5, 2]), DripTray, "p-a")); // Modifiers as they stand now.
    }

    [Fact]
    public void Drip_Tray_can_pick_the_Earl_unless_the_Earl_played_it()
    {
        Earl("p-b");
        Assert.Null(Play(Three([0, 5, 2]), DripTray, "p-a"));
        Assert.Equal("no_valid_target", Play(Three([0, 5, 2]), DripTray, "p-b"));
    }

    [Fact]
    public void Loose_Leaf_needs_somebody_to_roll_off_against()
    {
        Assert.Equal("no_valid_target", Play(_table.Snapshot([3, 6]), LooseLeaf, "p-a"));
        LastCuppa("p-b");
        Assert.Null(Play(Three(), LooseLeaf, "p-a"));
        TeaCosy("p-c");
        Assert.Equal("no_valid_target", Play(Three(), LooseLeaf, "p-a"));
    }

    private static RoundSnapshot AwaitingTarget(RoundSnapshot s, TestCard card, out Guid castId, int branch = 6)
    {
        (s, var row) = Hold(At(s, "open", "open"), card, "p-a");
        s = SnapshotPatcher.Apply(s, SpellCasting.Cast(s, Round, "p-a", new HeldCard(Held, row.Id), new CastRequest(), new ScriptedDieRoller(branch)).Writes);
        castId = s.SpellCasts.First(c => c.CardInstanceId == Held).Id;
        return At(s, "closed", "open");
    }

    [Fact]
    public void A_target_named_later_has_to_be_able_to_make_tea()
    {
        LastCuppa("p-b");
        foreach (var card in new[] { BrewIou, PgTipped, Wild })
        {
            var s = AwaitingTarget(Three(), card, out var cast);
            Assert.Equal("target_cannot_make_tea", Refused(() => SpellCasting.SetTarget(s, Round, cast, "p-a", "p-b")));
            Assert.Null(Refused(() => SpellCasting.SetTarget(s, Round, cast, "p-a", "p-c")));
        }
    }

    [Fact]
    public void Naming_a_target_later_never_gets_stuck_when_nobody_can_make_tea()
    {
        var s = AwaitingTarget(Three(), BrewIou, out var cast);
        LastCuppa("p-b");
        LastCuppa("p-c");
        s = s with { ActiveEffects = Three().ActiveEffects, SpellCasts = [.. Three().SpellCasts, .. s.SpellCasts], SpellCards = [.. Three().SpellCards, .. s.SpellCards], DeckInstances = [.. Three().DeckInstances, .. s.DeckInstances] };
        Assert.Null(Refused(() => SpellCasting.SetTarget(s, Round, cast, "p-a", "p-b")));
    }

    [Fact]
    public void Wild_Brew_Surge_turns_down_a_target_before_rolling()
    {
        LastCuppa("p-b");
        Assert.Equal("target_cannot_make_tea", Play(Three(), Wild, "p-a", "p-b")); // No die to roll.
        Assert.Null(Play(Three(), Wild, "p-a", "p-c", new ScriptedDieRoller(6)));
    }

    [Fact]
    public void Tea_Party_Revolts_chooser_cannot_pick_someone_who_cannot_make_tea()
    {
        LastCuppa("p-b");
        _table.Play("Tea Party Revolt", "p-c", "tea_maker_override", Revolt.Effect, role: "TABLE", reaction: false);
        var (s, _) = Advance(Three());
        Assert.Equal("target_cannot_make_tea", Refused(() => SpellDice.PickRevoltTarget(s, Round, "p-a", "p-b")));
        Assert.Null(Refused(() => SpellDice.PickRevoltTarget(s, Round, "p-a", "p-c")));
    }

    [Fact]
    public void Brewmageddon_forfeits_a_card_with_no_valid_target()
    {
        LastCuppa("p-b");
        LastCuppa("p-c");
        foreach (var card in new[] { BrewIou, LooseLeaf })
        {
            var (s, _) = Hold(At(Three(), "closed", "open"), card, "p-a");
            Assert.False(Compelled.HasLegalTarget(s, Round, "p-a", Held, new HashSet<Guid>()));
            (s, _) = Hold(At(new CardTable().Snapshot([3, 6, 12]), "closed", "open"), card, "p-a");
            Assert.True(Compelled.HasLegalTarget(s, Round, "p-a", Held, new HashSet<Guid>()));
        }
    }

    // Loose Leaf's roll-off.

    private RoundSnapshot WithLooseLeaf(params int[] rolls)
    {
        _table.Play("Loose Leaf", "p-a", "named_tea_maker_rolloff", target: "p-a", role: "CASTER");
        return _table.Snapshot(rolls);
    }

    private static string? EarlAfter(RoundSnapshot s) =>
        ActiveEffects.AsOf(s, Room, Round).SingleOrDefault(ActiveEffects.IsEarl)?.TargetPlayerId;

    [Fact]
    public void Loose_Leaf_skips_someone_who_cannot_make_tea()
    {
        LastCuppa("p-b");
        var (s, d) = Advance(WithLooseLeaf(3, 6, 12));
        AssertLooseLeaf(d, "p-a", "p-c");
        Assert.Equal("p-c", Roll(s, ("p-a", 9), ("p-c", 4)).Decision.Result.BrewerId);
    }

    [Fact]
    public void Loose_Leaf_skips_a_Tea_Cosy_holder_who_never_rolled()
    {
        TeaCosy("p-b");
        var s = WithLooseLeaf(3, 6, 12);
        AssertLooseLeaf(Advance(s with { Rolls = [.. s.Rolls.Where(r => r.PlayerId != "p-b")] }).Decision, "p-a", "p-c");
    }

    [Theory]
    [InlineData(9, 4, "p-b", "p-a")] // The Earl loses, makes tea and passes the title on.
    [InlineData(4, 9, "p-a", "p-b")]
    public void Loose_Leaf_rolls_off_against_the_Earl(int holder, int earl, string brewer, string earlAfter)
    {
        Earl("p-b");
        var (s, d) = Advance(WithLooseLeaf(3, 6, 12));
        AssertLooseLeaf(d, "p-a", "p-b");
        Assert.Equal("p-b", EarlAfter(s));
        (s, d) = Roll(s, ("p-a", 7), ("p-b", 7)); // Level, so they go again.
        Assert.Equal("tie", d.Result.Outcome);
        (s, d) = Roll(s, ("p-a", holder), ("p-b", earl));
        Assert.Equal(brewer, d.Result.BrewerId);
        Assert.Equal(earlAfter, EarlAfter(s));
    }

    [Fact]
    public void The_Earl_can_lose_after_the_holder_has_dropped_out()
    {
        Earl("p-b");
        var (s, d) = Advance(WithLooseLeaf(3, 6, 6));
        AssertLooseLeaf(d, "p-a", "p-b", "p-c");
        (s, _) = Roll(s, ("p-a", 15), ("p-b", 7), ("p-c", 7));
        (s, d) = Roll(s, ("p-b", 2), ("p-c", 7));
        Assert.Equal("p-b", d.Result.BrewerId);
        Assert.Equal("p-a", EarlAfter(s));
    }

    [Fact]
    public void An_Earl_who_loses_a_plain_tie_keeps_the_title()
    {
        Earl("p-b");
        LastCuppa("p-a");
        var (s, d) = Advance(WithLooseLeaf(3, 6)); // Nobody can make tea, so everyone rolls again.
        Assert.Equal(["p-a", "p-b"], d.Result.TiedPlayerIds!);
        (s, d) = Roll(s, ("p-a", 15), ("p-b", 7));
        Assert.Equal(("p-b", "p-b"), (d.Result.BrewerId, EarlAfter(s)));
    }

    private static void AssertLooseLeaf(Decision<AdvanceOutcome> d, params string[] players)
    {
        Assert.Equal(("tie", true), (d.Result.Outcome, d.Result.Rolloff));
        Assert.Equal(players, d.Result.TiedPlayerIds!.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Loose_Leaf_needs_an_opponent_who_rolled()
    {
        LastCuppa("p-b");
        _table.Play("Loaf of Lipton", "p-c", "tea_maker_override", Loaf.Effect, "p-c", role: "CASTER", reaction: false);
        Assert.Equal("no_valid_target", Play(Three(), LooseLeaf, "p-a"));
    }

    [Fact]
    public void A_Loose_Leaf_holder_who_did_not_roll_can_face_the_only_one_who_can_make_tea()
    {
        LastCuppa("p-b");
        _table.Play("Loaf of Lipton", "p-a", "tea_maker_override", Loaf.Effect, "p-a", role: "CASTER", reaction: false);
        var s = WithLooseLeaf(3, 6, 12);
        AssertLooseLeaf(Advance(s with { Rolls = [.. s.Rolls.Where(r => r.PlayerId != "p-a")] }).Decision, "p-a", "p-c");
    }

    [Theory]
    [InlineData("p-b", "p-c", null)]
    [InlineData("p-c", "p-b", "target_cannot_make_tea")]
    public void With_two_Revolts_the_newest_decides_whether_the_Earl_can_be_picked(string first, string second, string? refusal)
    {
        Earl("p-b");
        foreach (var caster in new[] { first, second })
            _table.Play("Tea Party Revolt", caster, "tea_maker_override", Revolt.Effect, role: "TABLE", reaction: false);
        var s = Three();
        s = s with { SpellCasts = [.. s.SpellCasts.Select(c => c.EffectKind != "tea_maker_override" ? c
            : c with { CastInputs = Json($$"""{"revolt_picker": "p-a", "revolt_pick_since": "2026-12-31T10:00:00+00:00"}""") })] };
        Assert.Equal(refusal, Refused(() => SpellDice.PickRevoltTarget(s, Round, "p-a", "p-b")));
    }

    [Theory]
    [InlineData(false, "no_valid_target")]
    [InlineData(true, null)] // Brewmageddon already checked it. Whatever changed since, the round can't wait on it.
    public void A_card_Brewmageddon_still_wants_can_always_be_played(bool compelled, string? refusal)
    {
        LastCuppa("p-b");
        LastCuppa("p-c");
        foreach (var card in new[] { LooseLeaf with { Stamp = "SELF" }, Revolt with { Stamp = "OPPONENT", Role = "TARGET", Effect = BrewIou.Effect } })
        {
            var (s, row) = Hold(At(Three(), "closed", "open"), card, "p-a");
            if (compelled)
            {
                var set = $$"""{"compelled": [{"player_id": "p-a", "card_instance_id": "{{Held}}", "casting_time": "{{card.Time}}"}]}""";
                var brew = new CardTable();
                var cast = brew.Play("Brewmageddon", "p-c", "compel_cast", role: "TABLE", inputs: set, reaction: false);
                var b = brew.Snapshot([3, 6, 12]);
                s = s with { SpellCasts = [.. s.SpellCasts, cast], SpellCards = [.. s.SpellCards, .. b.SpellCards], DeckInstances = [.. s.DeckInstances, .. b.DeckInstances] };
            }
            else if (card.Time == "A") s = At(s, "open", "open");
            var held = new HeldCard(Held, row.Id);
            Assert.Equal(refusal, Refused(() => _ = card.Time == "R"
                ? ReactionCasting.Cast(s, Round, "p-a", held, new ReactionCastRequest(), new NoDiceRoller())
                : SpellCasting.Cast(s, Round, "p-a", held, new CastRequest("p-b"), new NoDiceRoller())));
        }
    }
}
