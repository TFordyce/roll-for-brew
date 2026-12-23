using RollForBrew.Domain;
using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests;

public class DomainQueriesTests
{
    private static readonly Guid RoomId = Guid.Parse("10000000-0000-4000-8000-000000000001");
    private static readonly Guid Round1 = Guid.Parse("20000000-0000-4000-8000-000000000001");
    private static readonly Guid Round2 = Guid.Parse("20000000-0000-4000-8000-000000000002");
    private static readonly DateTimeOffset T0 = new(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);

    private static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement.Clone();

    // ---- DiceSpec

    [Fact]
    public void DiceSpec_parses_bounds_and_rolls()
    {
        var d6 = DiceSpec.Parse("1d6");
        Assert.Equal((1, 6, 1, 6), (d6.Count, d6.Sides, d6.Min, d6.Max));
        Assert.True(d6.Contains(1));
        Assert.True(d6.Contains(6));
        Assert.False(d6.Contains(0));
        Assert.False(d6.Contains(7));
        Assert.Equal(4, d6.Roll(new ScriptedDieRoller(4)));

        var twoD4 = DiceSpec.Parse("2d4");
        Assert.Equal((2, 8), (twoD4.Min, twoD4.Max));
        Assert.Equal(5, twoD4.Roll(new ScriptedDieRoller(2, 3)));

        Assert.Null(DiceSpec.TryParse(null));
        Assert.Null(DiceSpec.TryParse("d6"));
        Assert.Null(DiceSpec.TryParse("1d6+1"));
        Assert.Throws<InvalidOperationException>(() => DiceSpec.Parse("bad", "test"));
    }

    // ---- WardRules: block_copy drift fix (Brew-merang & Saucerer's Apprentice)

    [Theory]
    [InlineData("seize")]
    [InlineData("copy")]
    public void Dispelled_block_copy_ward_does_not_block_invocation(string invocationKind)
    {
        var snap = BuildBlockCopyScenario(invocationKind, dispelled: true, expired: false);

        Assert.Null(WardRules.FindBlockCopy(snap, Round2, "p-a"));

        var res = Evaluator.Evaluate(snap, Round2, new NoDiceRoller());
        Assert.DoesNotContain(res.Trace, t => t.DisplayKind == "warded");
        Assert.Contains(res.Trace, t => t.DisplayKind == invocationKind && t.Extras.TryGetValue("outcome", out var o) && o?.ToString() == "applied");
    }

    [Theory]
    [InlineData("seize")]
    [InlineData("copy")]
    public void Expired_block_copy_ward_does_not_block_invocation(string invocationKind)
    {
        var snap = BuildBlockCopyScenario(invocationKind, dispelled: false, expired: true);

        Assert.Null(WardRules.FindBlockCopy(snap, Round2, "p-a"));

        var res = Evaluator.Evaluate(snap, Round2, new NoDiceRoller());
        Assert.DoesNotContain(res.Trace, t => t.DisplayKind == "warded");
        Assert.Contains(res.Trace, t => t.DisplayKind == invocationKind && t.Extras.TryGetValue("outcome", out var o) && o?.ToString() == "applied");
    }

    [Theory]
    [InlineData("seize")]
    [InlineData("copy")]
    public void Live_block_copy_ward_blocks_invocation(string invocationKind)
    {
        var snap = BuildBlockCopyScenario(invocationKind, dispelled: false, expired: false);

        var hit = WardRules.FindBlockCopy(snap, Round2, "p-a");
        Assert.NotNull(hit);
        Assert.Equal("Bag for Life", hit.CardName);

        var res = Evaluator.Evaluate(snap, Round2, new NoDiceRoller());
        Assert.Contains(res.Trace, t => t.DisplayKind == "warded" && t.Extras.TryGetValue("ward_card_name", out var n) && n?.ToString() == "Bag for Life");
    }

    private static RoundSnapshot BuildBlockCopyScenario(string invocationKind, bool dispelled, bool expired)
    {
        var bagCard = new SpellCardRow(Guid.NewGuid(), "Bag for Life", "A", "SELF", "rare", "", null, "positive", "4th");
        var hexCard = new SpellCardRow(Guid.NewGuid(), "Hex", "A", "OPPONENT", "common", "", null, "negative", "4th");
        var detoxCard = new SpellCardRow(Guid.NewGuid(), "Greater Detox", "A", "PLAYER", "rare", "", null, null, "4th");
        var invCard = new SpellCardRow(Guid.NewGuid(),
            invocationKind == "seize" ? "Brew-merang" : "Saucerer's Apprentice", "R", "CARD", "rare", "", null, null, "4th");

        var bagInst = new DeckInstanceRow(Guid.NewGuid(), bagCard.Id, "in_deck", null);
        var hexInst = new DeckInstanceRow(Guid.NewGuid(), hexCard.Id, "in_deck", null);
        var detoxInst = new DeckInstanceRow(Guid.NewGuid(), detoxCard.Id, "in_deck", null);
        var invInst = new DeckInstanceRow(Guid.NewGuid(), invCard.Id, "in_deck", null);

        var bagCastId = Guid.NewGuid();
        var bagEffectId = Guid.NewGuid();
        var hexCastId = Guid.NewGuid();
        var invCastId = Guid.NewGuid();
        var winId = Guid.NewGuid();

        // Round1 resolved (where Bag for Life was cast if expired); Round2 closed (where invocation happens).
        var rounds = new List<RoundRow>
        {
            new(Round1, RoomId, "p-a", "resolved", T0.AddMinutes(-20), T0.AddMinutes(-15), T0.AddMinutes(-18), "p-b", 2, 0, 2, 0, [], null, null, null),
            new(Round2, RoomId, "p-a", "closed", T0, null, T0.AddSeconds(10), null, null, 0, 0, 0, [], null, null, null),
        };
        var participants = new List<RoundParticipantRow>
        {
            new(Round1, "p-a", T0.AddMinutes(-20), null),
            new(Round1, "p-b", T0.AddMinutes(-20), null),
            new(Round2, "p-a", T0, null),
            new(Round2, "p-b", T0, null),
        };
        var rolls = new List<RollRow>
        {
            new(Round2, "p-a", 0, 10, "in_app", 0, T0.AddSeconds(20), null, false, 0),
            new(Round2, "p-b", 0, 12, "in_app", 0, T0.AddSeconds(20), null, false, 0),
        };

        var casts = new List<SpellCastRow>
        {
            new(bagCastId, expired ? Round1 : Round2, "p-a", bagInst.Id, "p-a", false, "ward",
                Json("""{"block_copy": true}"""), null, T0.AddMinutes(-19), null, false, 1, "CASTER", null, null, null, null, 0, null),
            new(hexCastId, Round2, "p-a", hexInst.Id, "p-b", false, "flat_modifier",
                Json("""{"delta": -3}"""), null, T0.AddSeconds(5), null, false, 2, "TARGET", null, null, null, null, 0, null),
            new(invCastId, Round2, "p-b", invInst.Id, null, false, null, Json("{}"), hexCastId, T0.AddSeconds(30), winId, false, 4, "CARD",
                invocationKind == "seize"
                    ? Json($$"""{"seized_cast_id": "{{hexCastId}}"}""")
                    : Json($$"""{"copied_cast_id": "{{hexCastId}}", "copy_inputs": {"by_cast": {} } }"""),
                null, null, null, 0, null),
        };
        if (dispelled)
        {
            casts.Add(new SpellCastRow(Guid.NewGuid(), Round2, "p-b", detoxInst.Id, "p-a", false, "dispel",
                Json($$"""{"ended_effect_id": "{{bagEffectId}}"}"""), null, T0.AddSeconds(6), null, false, 3, null, null, null, null, null, 0, null));
        }

        var effects = new List<ActiveEffectRow>
        {
            // When expired = true, duration is 1 round and p-a already participated in resolved Round1.
            new(bagEffectId, RoomId, "p-a", "p-a", bagCastId, bagCard.Id, "ward",
                Json("""{"block_copy": true}"""), expired ? 1 : null, T0.AddMinutes(-19), false, null),
        };

        return new RoundSnapshot(
            RoomId, T0.AddMinutes(1),
            [new RoomRow(RoomId, false)], rounds, participants, [], rolls, casts, effects,
            [bagInst, hexInst, detoxInst, invInst],
            [bagCard, hexCard, detoxCard, invCard],
            [],
            [new RoomPlayerRow(RoomId, "p-a", 0), new RoomPlayerRow(RoomId, "p-b", 0)],
            [],
            [new ReactionWindowRow(winId, Round2, 0, "closed", PollRound: 1, OpenedAt: T0.AddSeconds(25), PollRoundStartedAt: T0.AddSeconds(25), ClosedAt: T0.AddSeconds(35))]);
    }

    // ---- Genie in the Teapot + Tea Heist drift fix

    [Fact]
    public void Genie_cannot_invoke_Tea_Heist_in_SpellCasting_or_Compelled_HasLegalTarget()
    {
        var genieCard = new SpellCardRow(Guid.NewGuid(), "Genie in the Teapot", "A", "CARD", "epic", "", null, null, "4th");
        var teaHeist = new SpellCardRow(Guid.NewGuid(), "Tea Heist", "A", "OPPONENT", "rare", "", null, null, "4th");
        var blessing = new SpellCardRow(Guid.NewGuid(), "Brewer's Blessing", "A", "PLAYER", "common", "", null, "positive", "4th");

        var genieInst = new DeckInstanceRow(Guid.NewGuid(), genieCard.Id, "held", "p-a");
        var heistEffect = new SpellCardEffectRow(Guid.NewGuid(), teaHeist.Id, "TARGET", "card_heist", Json("{}"), 1);
        var blessingEffect = new SpellCardEffectRow(Guid.NewGuid(), blessing.Id, "TARGET", "flat_modifier", Json("""{"delta": 3}"""), 1);

        var snap = new RoundSnapshot(
            RoomId, T0,
            [new RoomRow(RoomId, false)],
            [new RoundRow(Round1, RoomId, "p-a", "open", T0, null, null, null, null, 0, 0, 0, [], null, null, null)],
            [new RoundParticipantRow(Round1, "p-a", T0, null), new RoundParticipantRow(Round1, "p-b", T0, null)],
            [], [], [], [],
            [genieInst],
            [genieCard, teaHeist, blessing],
            [heistEffect, blessingEffect],
            [new RoomPlayerRow(RoomId, "p-a", 0), new RoomPlayerRow(RoomId, "p-b", 0)],
            []);

        var onlyTeaHeistInDeck = new HashSet<Guid> { teaHeist.Id };

        // Authoritative query rejects Tea Heist.
        Assert.False(RoundQueries.IsGenieInvokable(snap, teaHeist, onlyTeaHeistInDeck));
        // Compelled.HasLegalTarget now agrees (previously drifted and returned true).
        Assert.False(Compelled.HasLegalTarget(snap, Round1, "p-a", genieInst.Id, onlyTeaHeistInDeck));
        // SpellCasting.Cast refuses with cast_choice_required.
        var refusal = Assert.Throws<RefusalException>(() => SpellCasting.Cast(
            snap with { InDeckCardIds = [.. onlyTeaHeistInDeck] }, Round1, "p-a", new RollForBrew.Domain.Commands.HeldCard(genieInst.Id, genieCard.Id),
            new CastRequest(TargetPlayerId: "p-b", InvokedCardName: "Tea Heist"), new NoDiceRoller()));
        Assert.Equal("cast_choice_required", refusal.Code);

        // With an invokable card in the deck, both agree it is legal.
        var withBlessingInDeck = new HashSet<Guid> { teaHeist.Id, blessing.Id };
        Assert.True(RoundQueries.IsGenieInvokable(snap, blessing, withBlessingInDeck));
        Assert.True(Compelled.HasLegalTarget(snap, Round1, "p-a", genieInst.Id, withBlessingInDeck));
    }

    // ---- RoundQueries: PickLowest, FreeHandSlot, RollExemptions open-window guard

    [Fact]
    public void PickLowest_handles_nat1_reduced_nat1_all_nat20_and_ordinal_ties()
    {
        Assert.Equal(["p-a"], RoundQueries.PickLowest([new("p-b", 12, 0m), new("p-a", 5, 0m)]));
        Assert.Equal(["p-a", "p-b"], RoundQueries.PickLowest([new("p-b", 6, 0m), new("p-a", 6, 0m)]));
        Assert.Equal(["p-b"], RoundQueries.PickLowest([new("p-a", 1, 3m), new("p-b", 1, 1m)]));
        // Dice-reduced 1 is not a natural 1.
        Assert.Equal(["p-b"], RoundQueries.PickLowest([new("p-a", 1, 5m, DiceReduced: true), new("p-b", 2, 0m)]));
        // All natural 20s fall to lowest modifier.
        Assert.Equal(["p-b"], RoundQueries.PickLowest([new("p-a", 20, 4m), new("p-b", 20, 1m)]));
        Assert.Empty(RoundQueries.PickLowest([]));
    }

    [Fact]
    public void FreeHandSlot_returns_held_then_pending_swap_then_null()
    {
        var cardId = Guid.NewGuid();
        Assert.Equal("held", RoundQueries.FreeHandSlot([], "p-a"));
        Assert.Equal("pending_swap", RoundQueries.FreeHandSlot([new DeckInstanceRow(Guid.NewGuid(), cardId, "held", "p-a")], "p-a"));
        Assert.Null(RoundQueries.FreeHandSlot([
            new DeckInstanceRow(Guid.NewGuid(), cardId, "held", "p-a"),
            new DeckInstanceRow(Guid.NewGuid(), cardId, "pending_swap", "p-a"),
        ], "p-a"));
    }

    [Fact]
    public void RollExemptions_ignores_counters_until_layer_zero_window_closes()
    {
        var loaf = new SpellCardRow(Guid.NewGuid(), "Loaf of Lipton", "A", "SELF", "rare", "", null, null, "4th");
        var counter = new SpellCardRow(Guid.NewGuid(), "Tannin Tantrum", "R", "CARD", "common", "", null, null, "4th");
        var loafInst = new DeckInstanceRow(Guid.NewGuid(), loaf.Id, "in_deck", null);
        var counterInst = new DeckInstanceRow(Guid.NewGuid(), counter.Id, "in_deck", null);
        var loafCastId = Guid.NewGuid();
        var winId = Guid.NewGuid();

        RoundSnapshot Make(string windowStatus) => new(
            RoomId, T0,
            [new RoomRow(RoomId, false)],
            [new RoundRow(Round1, RoomId, "p-a", "closed", T0, null, T0, null, null, 0, 0, 0, [], null, null, null)],
            [new RoundParticipantRow(Round1, "p-a", T0, null), new RoundParticipantRow(Round1, "p-b", T0, null)],
            [], [],
            [
                new SpellCastRow(loafCastId, Round1, "p-a", loafInst.Id, "p-a", false, "tea_maker_override",
                    Json("""{"mode": "chosen", "exempt_from_rolling": true}"""), null, T0, null, false, 1, "CASTER", null, null, null, null, 0, null),
                new SpellCastRow(Guid.NewGuid(), Round1, "p-b", counterInst.Id, null, false, "contested_negate",
                    Json("{}"), loafCastId, T0.AddSeconds(5), winId, false, 2, "CARD", Json("""{"dc_d20": 20, "dc": 5}"""), null, null, null, 0, null),
            ],
            [], [loafInst, counterInst], [loaf, counter], [],
            [new RoomPlayerRow(RoomId, "p-a", 0), new RoomPlayerRow(RoomId, "p-b", 0)],
            [],
            [new ReactionWindowRow(winId, Round1, 0, windowStatus, PollRound: 1, OpenedAt: T0, PollRoundStartedAt: T0, ClosedAt: windowStatus == "closed" ? T0.AddSeconds(10) : null)]);

        // Window open: counter does not un-exempt p-a yet.
        Assert.Single(RoundQueries.RollExemptions(Make("open"), Round1));
        // Window closed: counter takes effect and p-a is no longer exempt.
        Assert.Empty(RoundQueries.RollExemptions(Make("closed"), Round1));
    }
}
