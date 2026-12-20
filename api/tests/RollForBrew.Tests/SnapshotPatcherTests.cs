using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests;

/// <summary>Focused unit tests for <see cref="SnapshotPatcher"/> and single-pass
/// <see cref="AdvanceRound"/> / <see cref="StallEnforcement"/> transitions.</summary>
public class SnapshotPatcherTests
{
    private static readonly Guid Room = Guid.NewGuid();
    private static readonly Guid Round = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly SpellCardRow Yorkshire = new(Guid.NewGuid(), "Yorkshire Terror", "A", "OPPONENT", "common", "", null, null);
    private static readonly SpellCardRow Counter = new(Guid.NewGuid(), "Tannin Tantrum", "R", "CARD", "common", "", null, null);
    private static readonly SpellCardRow Brewmageddon = new(Guid.NewGuid(), "Brewmageddon", "A", "TABLE", "epic", "", null, null);

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static RoundSnapshot BaseSnapshot(
        string status = "closed",
        IEnumerable<RollRow>? rolls = null,
        IEnumerable<SpellCastRow>? casts = null,
        IEnumerable<DeckInstanceRow>? deck = null,
        IEnumerable<ReactionWindowRow>? windows = null) =>
        new(
            Room, Now,
            [new RoomRow(Room, false)],
            [new RoundRow(Round, Room, "p-a", status, Now.AddMinutes(-10), null, status == "open" ? null : Now.AddMinutes(-8), null, null, 0, 0, 0, [], null, null, null)],
            [
                new RoundParticipantRow(Round, "p-a", Now.AddMinutes(-10), null),
                new RoundParticipantRow(Round, "p-b", Now.AddMinutes(-10), null),
                new RoundParticipantRow(Round, "p-c", Now.AddMinutes(-10), null),
            ],
            [],
            [.. rolls ?? []],
            [.. casts ?? []],
            [],
            [.. deck ?? []],
            [Yorkshire, Counter, Brewmageddon],
            [],
            [new RoomPlayerRow(Room, "p-a", 0), new RoomPlayerRow(Room, "p-b", 0), new RoomPlayerRow(Room, "p-c", 0)],
            [],
            [.. windows ?? []]);

    [Fact]
    public void Empty_writes_return_the_same_snapshot_instance()
    {
        var s = BaseSnapshot();
        Assert.Same(s, SnapshotPatcher.Apply(s, []));
    }

    [Fact]
    public void Window_lifecycle_and_cast_attachment_writes_patch_snapshot_in_order()
    {
        var c1 = new SpellCastRow(Guid.NewGuid(), Round, "p-a", Guid.NewGuid(), "p-b", false, "forced_reroll", J("{}"), null, Now,
            null, false, 1, "TARGET", null, null, null, null, 0, null);
        var winId = Guid.NewGuid();
        var s = BaseSnapshot(casts: [c1]);

        var patched = SnapshotPatcher.Apply(s,
        [
            new OpenReactionWindow(winId, Round, 0),
            new AttachCastsToWindow(winId, [c1.Id]),
            new InsertReactionPasses(winId, 1, ["p-a"], "pass"),
            new BumpReactionPoll(winId),
            new CloseReactionWindow(winId),
        ]);

        var win = Assert.Single(patched.Windows);
        Assert.Equal((winId, "closed", 2, (DateTimeOffset?)Now), (win.Id, win.Status, win.PollRound, win.ClosedAt));
        Assert.Equal(winId, Assert.Single(patched.SpellCasts).ReactionWindowId);
        Assert.Equal(("p-a", "pass"), (Assert.Single(patched.Passes).PlayerId, patched.Passes[0].Reason));
    }

    [Fact]
    public void Returning_cards_updates_in_deck_for_real_instances_and_parks_test_copies()
    {
        var realInst = Guid.NewGuid();
        var testInst = Guid.NewGuid();
        var s = BaseSnapshot(deck:
        [
            new DeckInstanceRow(realInst, Yorkshire.Id, "held", "p-a", IsTestCopy: false),
            new DeckInstanceRow(testInst, Counter.Id, "held", "p-b", IsTestCopy: true),
        ]);

        var patched = SnapshotPatcher.Apply(s, [new ReturnCardToDeck(realInst), new ReturnCardToDeck(testInst)]);

        Assert.Equal(("in_deck", (string?)null), (patched.DeckInstances[0].Location, patched.DeckInstances[0].HeldByPlayer));
        Assert.Equal(("test_spent", (string?)null), (patched.DeckInstances[1].Location, patched.DeckInstances[1].HeldByPlayer));
        Assert.Contains(Yorkshire.Id, patched.InDeck);
        Assert.DoesNotContain(Counter.Id, patched.InDeck);
    }

    [Fact]
    public void Draw_writes_patch_pending_draws_deck_instances_and_redirect_cast_inputs()
    {
        var markCast = new SpellCastRow(Guid.NewGuid(), Round, "p-b", Guid.NewGuid(), "p-a", false, "draw_redirect",
            J("""{"persist": true, "trigger": "next_crit"}"""), null, Now, null, false, 1, "TARGET", null, null, null, null, 0, null);
        var inst = Guid.NewGuid();
        var testInst = Guid.NewGuid();
        var s = BaseSnapshot(casts: [markCast], deck: [new DeckInstanceRow(inst, Yorkshire.Id, "in_deck", null)]);

        var patched = SnapshotPatcher.Apply(s,
        [
            new InsertPendingSpellDraw(Round, "p-b", "nat20"),
            new ConsumeDrawRedirectMark(markCast.Id, "redirected", ConsumedByRound: Round, ConsumedAtLayer: 0, ConsumedInGeneration: 0),
            new LandCardInstance(inst, "held", "p-b"),
            new InsertTestCardInstance(testInst, Counter.Id, "held", "p-c"),
        ]);

        var pd = Assert.Single(patched.PendingDraws);
        Assert.Equal((Round, "p-b", "nat20"), (pd.RoundId, pd.PlayerId, pd.Trigger));
        Assert.Equal("redirected", patched.SpellCasts[0].CastInputs!.Value.GetProperty("draw_redirect_outcome").GetString());
        Assert.Equal(Round.ToString(), patched.SpellCasts[0].CastInputs!.Value.GetProperty("consumed_by_round").GetString());
        Assert.Equal(("held", "p-b"), (patched.DeckInstances[0].Location, patched.DeckInstances[0].HeldByPlayer));
        Assert.Equal((testInst, true), (patched.DeckInstances[1].Id, patched.DeckInstances[1].IsTestCopy));

        var cleared = SnapshotPatcher.Apply(patched, new DeletePendingSpellDraw(Round, "p-b"));
        Assert.Empty(cleared.PendingDraws);
    }

    [Fact]
    public void Single_pass_AdvanceRound_opens_attaches_pre_roll_forced_reroll_closes_and_resolves()
    {
        var rerollInst = Guid.NewGuid();
        var rerollCast = new SpellCastRow(Guid.NewGuid(), Round, "p-a", rerollInst, "p-c", false, "forced_reroll",
            J("{}"), null, Now.AddMinutes(-9), null, false, 1, "TARGET", null, null, null, null, 0, null);
        var rolls = new[]
        {
            new RollRow(Round, "p-a", 0, 12, "in_app", 0, Now, null, false, 0),
            new RollRow(Round, "p-b", 0, 8, "in_app", 0, Now, null, false, 0),
            new RollRow(Round, "p-c", 0, 18, "in_app", 0, Now, null, false, 0),
        };
        var s = BaseSnapshot(rolls: rolls, casts: [rerollCast], deck: [new DeckInstanceRow(rerollInst, Yorkshire.Id, "in_deck", null)]);
        var winId = Guid.NewGuid();

        // Scripted d20 = 3 forces p-c's 18 down to 3, making p-c the brewer — proving AttachCastsToWindow
        // took effect in-memory before RollShim and Evaluator ran in the same single pass.
        var d = AdvanceRound.Decide(s, Round, AdvanceRound.Entry.Advance, new ScriptedDieRoller(3), () => winId);

        Assert.Equal("windowOpened", d.Result["outcome"]!.GetValue<string>());
        Assert.True(d.Result["window_closed"]!.GetValue<bool>());
        Assert.Equal("p-c", d.Result["finalization"]!["brewer_id"]!.GetValue<string>());
        Assert.Equal(new OpenReactionWindow(winId, Round, 0), d.Writes[0]);
        var attach = Assert.IsType<AttachCastsToWindow>(d.Writes[1]);
        Assert.Equal(winId, attach.WindowId);
        Assert.Equal([rerollCast.Id], attach.CastIds);
        Assert.Equal(new CloseReactionWindow(winId), d.Writes[2]);
        Assert.Contains(d.Writes, w => w is SetRollValue { PlayerId: "p-c", Value: 3 });
        Assert.Contains(d.Writes, w => w is SetRoundResolution { BrewerId: "p-c" });
        Assert.Equal(["layer-rolls-revealed", "round-revealed"], d.Events.Select(e => e.Name));
    }

    [Fact]
    public void Single_pass_AdvanceRound_keeps_window_open_when_a_participant_holds_a_reaction_card()
    {
        var rxInst = Guid.NewGuid();
        var rolls = new[]
        {
            new RollRow(Round, "p-a", 0, 12, "in_app", 0, Now, null, false, 0),
            new RollRow(Round, "p-b", 0, 8, "in_app", 0, Now, null, false, 0),
            new RollRow(Round, "p-c", 0, 18, "in_app", 0, Now, null, false, 0),
        };
        var s = BaseSnapshot(rolls: rolls, deck: [new DeckInstanceRow(rxInst, Counter.Id, "held", "p-b")]);
        var winId = Guid.NewGuid();

        var d = AdvanceRound.Decide(s, Round, AdvanceRound.Entry.Advance, new NoDiceRoller(), () => winId);

        Assert.False(d.Result["window_closed"]!.GetValue<bool>());
        Assert.Null(d.Result["finalization"]);
        Assert.Equal([new OpenReactionWindow(winId, Round, 0)], d.Writes);
        Assert.Equal(["layer-rolls-revealed"], d.Events.Select(e => e.Name));
    }

    [Fact]
    public void Single_pass_StallEnforcement_excludes_stalled_roller_and_resolves_round_in_one_decision()
    {
        // p-a and p-b rolled; p-c stalled past 5 minutes -> excluded, window opens & closes, p-b brews.
        var rolls = new[]
        {
            new RollRow(Round, "p-a", 0, 14, "in_app", 0, Now.AddMinutes(-7), null, false, 0),
            new RollRow(Round, "p-b", 0, 5, "in_app", 0, Now.AddMinutes(-7), null, false, 0),
        };
        var s = BaseSnapshot(rolls: rolls);
        var winId = Guid.NewGuid();

        var d = StallEnforcement.Decide(s, Round, new NoDiceRoller(), () => winId);

        var action = Assert.IsType<ExcludeStalledRollers>(d.Result);
        Assert.Equal(["p-c"], action.PlayerIds);
        Assert.Equal(new ExcludeParticipant(Round, "p-c", 0), d.Writes[0]);
        Assert.Contains(new OpenReactionWindow(winId, Round, 0), d.Writes);
        Assert.Contains(new CloseReactionWindow(winId), d.Writes);
        Assert.Contains(d.Writes, w => w is SetRoundResolution { BrewerId: "p-b" });
        Assert.Equal(["room-changed", "layer-rolls-revealed", "round-revealed"], d.Events.Select(e => e.Name));
    }

    [Fact]
    public void Single_pass_AdvanceRound_forfeit_trace_source_cast_id_matches_ForfeitCompelledCard_CastId()
    {
        // p-a cast Brewmageddon compelling p-a with a CARD-targeting Reaction (Tannin Tantrum).
        // With no other player's cast to target, AdvanceRound forfeits it, closes the empty window,
        // and finalizes in the same pass; the trace's source_cast.cast_id must match ForfeitCompelledCard.CastId.
        var bmInst = Guid.NewGuid();
        var rxInst = Guid.NewGuid();
        var bmCastId = Guid.NewGuid();
        var bmCast = new SpellCastRow(bmCastId, Round, "p-a", bmInst, null, false, "compel_cast", J("{}"), null, Now.AddMinutes(-9),
            null, false, 1, "TABLE",
            J($$"""{"compelled": [{"player_id": "p-a", "card_instance_id": "{{rxInst}}", "casting_time": "R"}]}"""),
            null, null, null, 0, null);
        var rolls = new[]
        {
            new RollRow(Round, "p-a", 0, 14, "in_app", 0, Now, null, false, 0),
            new RollRow(Round, "p-b", 0, 5, "in_app", 0, Now, null, false, 0),
            new RollRow(Round, "p-c", 0, 18, "in_app", 0, Now, null, false, 0),
        };
        var s = BaseSnapshot(rolls: rolls, casts: [bmCast], deck:
        [
            new DeckInstanceRow(bmInst, Brewmageddon.Id, "in_deck", null),
            new DeckInstanceRow(rxInst, Counter.Id, "held", "p-a"),
        ]);
        var forfeitCastId = Guid.NewGuid();
        var windowId = Guid.NewGuid();
        var ids = new Queue<Guid>([forfeitCastId, windowId]);

        var d = AdvanceRound.Decide(s, Round, AdvanceRound.Entry.Advance, new NoDiceRoller(), ids.Dequeue);

        Assert.True(d.Result["window_closed"]!.GetValue<bool>());
        Assert.Equal("p-b", d.Result["finalization"]!["brewer_id"]!.GetValue<string>());
        var forfeit = Assert.Single(d.Writes.OfType<ForfeitCompelledCard>());
        Assert.Equal(forfeitCastId, forfeit.CastId);

        var traceWrite = Assert.Single(d.Writes.OfType<SetRoundTraceAndSummary>());
        var trace = JsonDocument.Parse(traceWrite.TraceJson).RootElement;
        var forfeitStep = Assert.Single(trace.EnumerateArray(), e => e.GetProperty("display_kind").GetString() == "forfeit");
        Assert.Equal(forfeit.CastId, forfeitStep.GetProperty("source_cast").GetProperty("cast_id").GetGuid());
    }

    [Fact]
    public void Single_pass_StallEnforcement_forfeit_trace_source_cast_id_matches_ForfeitCompelledCard_CastId()
    {
        // p-b stalled on a compelled Action cast after everyone rolled; StallEnforcement forfeits it
        // and advances through window open/close + resolution in one pass.
        var bmInst = Guid.NewGuid();
        var actInst = Guid.NewGuid();
        var bmCastId = Guid.NewGuid();
        var bmCast = new SpellCastRow(bmCastId, Round, "p-a", bmInst, null, false, "compel_cast", J("{}"), null, Now.AddMinutes(-9),
            null, false, 1, "TABLE",
            J($$"""{"compelled": [{"player_id": "p-b", "card_instance_id": "{{actInst}}", "casting_time": "A"}]}"""),
            null, null, null, 0, null);
        var rolls = new[]
        {
            new RollRow(Round, "p-a", 0, 14, "in_app", 0, Now.AddMinutes(-7), null, false, 0),
            new RollRow(Round, "p-b", 0, 5, "in_app", 0, Now.AddMinutes(-7), null, false, 0),
            new RollRow(Round, "p-c", 0, 18, "in_app", 0, Now.AddMinutes(-7), null, false, 0),
        };
        var s = BaseSnapshot(rolls: rolls, casts: [bmCast], deck:
        [
            new DeckInstanceRow(bmInst, Brewmageddon.Id, "in_deck", null),
            new DeckInstanceRow(actInst, Yorkshire.Id, "held", "p-b"),
        ]);
        var forfeitCastId = Guid.NewGuid();
        var windowId = Guid.NewGuid();
        var ids = new Queue<Guid>([forfeitCastId, windowId]);

        var d = StallEnforcement.Decide(s, Round, new NoDiceRoller(), ids.Dequeue);

        Assert.IsType<ForfeitStalledCompelledCasts>(d.Result);
        var forfeit = Assert.Single(d.Writes.OfType<ForfeitCompelledCard>());
        Assert.Equal(forfeitCastId, forfeit.CastId);

        var traceWrite = Assert.Single(d.Writes.OfType<SetRoundTraceAndSummary>());
        var trace = JsonDocument.Parse(traceWrite.TraceJson).RootElement;
        var forfeitStep = Assert.Single(trace.EnumerateArray(), e => e.GetProperty("display_kind").GetString() == "forfeit");
        Assert.Equal(forfeit.CastId, forfeitStep.GetProperty("source_cast").GetProperty("cast_id").GetGuid());
    }
}
