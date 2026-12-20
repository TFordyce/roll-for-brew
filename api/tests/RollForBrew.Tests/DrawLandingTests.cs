using RollForBrew.Domain;
using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests;

/// <summary>Pure unit tests for <see cref="DrawLanding"/>: Marked for Brew crit redirects,
/// Stale Biscuit draw redirects/fizzles, card landing (held / pending_swap / nat1 forced swap),
/// and admin allocation write planning.</summary>
public class DrawLandingTests
{
    private static readonly Guid Room = Guid.NewGuid();
    private static readonly Guid PrevRound = Guid.NewGuid();
    private static readonly Guid Round = Guid.NewGuid();
    private static readonly Guid MarkCard = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static RoundSnapshot Snapshot(
        IEnumerable<SpellCastRow>? casts = null,
        IEnumerable<ActiveEffectRow>? effects = null,
        IEnumerable<PendingSpellDrawRow>? pendingDraws = null) =>
        new(
            Room, Now,
            [new RoomRow(Room, false)],
            [
                new RoundRow(PrevRound, Room, "p-a", "resolved", Now.AddHours(-2), Now.AddHours(-1), Now.AddHours(-2), "p-a", 2, 0, 2, 0, [], null, null, null),
                new RoundRow(Round, Room, "p-a", "closed", Now.AddMinutes(-10), null, Now.AddMinutes(-8), null, null, 0, 0, 0, [], null, null, null),
            ],
            [
                new RoundParticipantRow(PrevRound, "p-a", Now.AddHours(-2), null),
                new RoundParticipantRow(PrevRound, "p-b", Now.AddHours(-2), null),
                new RoundParticipantRow(Round, "p-a", Now.AddMinutes(-10), null),
                new RoundParticipantRow(Round, "p-b", Now.AddMinutes(-10), null),
            ],
            [], [],
            [.. casts ?? []],
            [.. effects ?? []],
            [],
            [new SpellCardRow(MarkCard, "Marked for Brew", "A", "OPPONENT", "rare", "", null, null)],
            [],
            [new RoomPlayerRow(Room, "p-a", 0), new RoomPlayerRow(Room, "p-b", 0)],
            [],
            PendingSpellDraws: [.. pendingDraws ?? []]);

    private static (SpellCastRow Cast, ActiveEffectRow Effect) CritMark(
        Guid roundId, string caster, string target, string? castInputs = null, DateTimeOffset? createdAt = null)
    {
        var ep = J("""{"persist": true, "trigger": "next_crit", "participated_rounds_after_cast": 5}""");
        var cast = new SpellCastRow(Guid.NewGuid(), roundId, caster, Guid.NewGuid(), target, false, "draw_redirect",
            ep, null, createdAt ?? Now.AddHours(-2), null, false, 1, "TARGET",
            castInputs is null ? null : J(castInputs), null, null, null, 0, null);
        var effect = new ActiveEffectRow(Guid.NewGuid(), Room, target, caster, cast.Id, MarkCard, "draw_redirect",
            ep, null, createdAt ?? Now.AddHours(-2), false, null);
        return (cast, effect);
    }

    // ---- Marked for Brew (crit redirect)

    [Fact]
    public void RecordCritDraw_rejects_invalid_triggers()
    {
        var ex = Assert.Throws<RefusalException>(() => DrawLanding.RecordCritDraw(Snapshot(), Round, "p-a", "nat19"));
        Assert.Equal("invalid_draw_trigger", ex.Code);
    }

    [Fact]
    public void Crit_with_live_mark_redirects_to_beneficiary_and_spends_mark()
    {
        var (cast, eff) = CritMark(PrevRound, "p-b", "p-a");
        var d = DrawLanding.RecordCritDraw(Snapshot([cast], [eff]), Round, "p-a", "nat20");

        Assert.Equal("p-b", d.Result);
        Assert.Equal<Write>(
        [
            new ConsumeDrawRedirectMark(cast.Id, "redirected", ConsumedByRound: Round, ConsumedAtLayer: 0, ConsumedInGeneration: 0),
            new InsertPendingSpellDraw(Round, "p-b", "nat20"),
        ], d.Writes);
    }

    [Fact]
    public void Crit_fizzles_when_beneficiary_already_has_a_pending_draw_this_round()
    {
        var (cast, eff) = CritMark(PrevRound, "p-b", "p-a");
        var s = Snapshot([cast], [eff], pendingDraws: [new PendingSpellDrawRow(Round, "p-b", "nat1")]);

        var d = DrawLanding.RecordCritDraw(s, Round, "p-a", "nat20");

        Assert.Equal("p-a", d.Result);
        Assert.Equal<Write>(
        [
            new ConsumeDrawRedirectMark(cast.Id, "fizzled", ConsumedByRound: Round, ConsumedAtLayer: 0, ConsumedInGeneration: 0),
            new InsertPendingSpellDraw(Round, "p-a", "nat20"),
        ], d.Writes);
    }

    [Fact]
    public void Crit_ignores_mark_cast_in_the_same_round_and_retries_are_idempotent()
    {
        var (sameRoundCast, sameRoundEff) = CritMark(Round, "p-b", "p-a");
        var same = DrawLanding.ResolveCritRedirect(Snapshot([sameRoundCast], [sameRoundEff]), Round, "p-a");
        Assert.Equal("p-a", same.Recipient);
        Assert.Empty(same.Writes);

        var (olderCast, olderEff) = CritMark(PrevRound, "p-b", "p-a");
        var s = Snapshot([olderCast], [olderEff]);
        var first = DrawLanding.RecordCritDraw(s, Round, "p-a", "nat20");
        var after = SnapshotPatcher.Apply(s, first.Writes);

        var retry = DrawLanding.ResolveCritRedirect(after, Round, "p-a");
        Assert.Equal("p-b", retry.Recipient);
        Assert.Empty(retry.Writes);
    }

    // ---- Card landing + Stale Biscuit

    [Fact]
    public void Empty_deck_emits_no_writes_and_no_swap()
    {
        var res = DrawLanding.LandDrawnCard("p-a", null, "nat20", null, null, null);
        Assert.False(res.NeedsSwapDecision);
        Assert.Empty(res.Writes);
    }

    [Fact]
    public void Landing_without_mark_handles_empty_hand_nat20_swap_and_nat1_forced_swap()
    {
        var drawn = Guid.NewGuid();
        var held = Guid.NewGuid();
        var drawId = Guid.NewGuid();

        var empty = DrawLanding.LandDrawnCard("p-a", drawn, "nat20", null, null, null, () => drawId);
        Assert.False(empty.NeedsSwapDecision);
        Assert.Equal<Write>([new LandCardInstance(drawn, "held", "p-a"), new RecordSpellDraw(drawId, "p-a", drawn, "nat20")], empty.Writes);

        var nat20Swap = DrawLanding.LandDrawnCard("p-a", drawn, "nat20", null, null, held, () => drawId);
        Assert.True(nat20Swap.NeedsSwapDecision);
        Assert.Equal<Write>([new LandCardInstance(drawn, "pending_swap", "p-a"), new RecordSpellDraw(drawId, "p-a", drawn, "nat20")], nat20Swap.Writes);

        var nat1Forced = DrawLanding.LandDrawnCard("p-a", drawn, "nat1", null, null, held, () => drawId);
        Assert.False(nat1Forced.NeedsSwapDecision);
        Assert.Equal<Write>(
        [
            new ReturnCardToDeck(held),
            new LandCardInstance(drawn, "held", "p-a"),
            new RecordSpellDraw(drawId, "p-a", drawn, "nat1"),
        ], nat1Forced.Writes);
    }

    [Fact]
    public void Stale_biscuit_redirects_to_beneficiary_free_slot_and_fizzles_on_full_hand()
    {
        var drawn = Guid.NewGuid();
        var held = Guid.NewGuid();
        var drawId = Guid.NewGuid();
        var mark = new LiveDrawMark("p-b", Guid.NewGuid());

        // Beneficiary already holds one card -> lands in beneficiary's pending_swap (never a nat1 forced swap).
        var redirected = DrawLanding.LandDrawnCard("p-a", drawn, "nat1", mark, "pending_swap", held, () => drawId);
        Assert.False(redirected.NeedsSwapDecision);
        Assert.Equal<Write>(
        [
            new LandCardInstance(drawn, "pending_swap", "p-b"),
            new RecordSpellDraw(drawId, "p-b", drawn, "nat1"),
            new ConsumeDrawRedirectMark(mark.SourceCastId, "redirected", ConsumedByDraw: drawId),
        ], redirected.Writes);

        // Beneficiary hand is full (freeSlot == null) -> fizzles and drawer's own nat20 keep-or-swap applies.
        var fizzled = DrawLanding.LandDrawnCard("p-a", drawn, "nat20", mark, null, held, () => drawId);
        Assert.True(fizzled.NeedsSwapDecision);
        Assert.Equal<Write>(
        [
            new LandCardInstance(drawn, "pending_swap", "p-a"),
            new RecordSpellDraw(drawId, "p-a", drawn, "nat20"),
            new ConsumeDrawRedirectMark(mark.SourceCastId, "fizzled", ConsumedByDraw: drawId),
        ], fizzled.Writes);
    }

    // ---- Admin allocation write planning

    [Fact]
    public void PlanAllocation_emits_dumb_writes_for_real_instances_test_copies_and_stale_biscuit()
    {
        var cardId = Guid.NewGuid();
        var inst = Guid.NewGuid();
        var mark = new LiveDrawMark("p-b", Guid.NewGuid());
        var ids = new Queue<Guid>([Guid.NewGuid(), Guid.NewGuid()]);

        var realRedirect = DrawLanding.PlanAllocation(
            new AllocationFacts(true, inst, "in_deck", null, mark, "pending_swap", null),
            cardId, "p-a", "beneficiary", () => ids.Dequeue());
        Assert.Equal((inst, "p-b", "redirected", false), (realRedirect.InstanceId, realRedirect.RecipientPlayerId, realRedirect.DrawRedirectOutcome, realRedirect.IsTestCopy));
        var drawWrite = Assert.IsType<RecordSpellDraw>(realRedirect.Writes[1]);
        Assert.Equal<Write>(
        [
            new LandCardInstance(inst, "pending_swap", "p-b"),
            drawWrite,
            new ConsumeDrawRedirectMark(mark.SourceCastId, "redirected", ConsumedByDraw: drawWrite.DrawId),
        ], realRedirect.Writes);

        var copyId = Guid.NewGuid();
        var copyDrawId = Guid.NewGuid();
        var copyIds = new Queue<Guid>([copyId, copyDrawId]);
        var testAlloc = DrawLanding.PlanAllocation(
            new AllocationFacts(true, inst, "held", "Someone", null, null, null, TargetIsTest: true),
            cardId, "p-test", null, () => copyIds.Dequeue());
        Assert.Equal((copyId, "p-test", (string?)null, true), (testAlloc.InstanceId, testAlloc.RecipientPlayerId, testAlloc.DrawRedirectOutcome, testAlloc.IsTestCopy));
        Assert.Equal<Write>(
        [
            new InsertTestCardInstance(copyId, cardId, "held", "p-test"),
            new RecordSpellDraw(copyDrawId, "p-test", copyId, "admin_allocation"),
        ], testAlloc.Writes);
    }
}
