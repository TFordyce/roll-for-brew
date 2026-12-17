using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.RoomView;
using RollForBrew.Domain.Snapshot;
using SnapWindow = RollForBrew.Domain.Snapshot.ReactionWindowRow;

namespace RollForBrew.Tests;

/// <summary>Seam 1 for #558: what passing, Skip-voting, timing out and closing a Reaction Window
/// decide, and the one Reaction Source predicate, without a database. The same rules run
/// against real Postgres in <see cref="ReactionWindowHttpTests"/>.</summary>
public class ReactionWindowsTests
{
    private static readonly Guid Room = Guid.NewGuid();
    private static readonly Guid Round = Guid.NewGuid();
    private static readonly Guid PrevRound = Guid.NewGuid();
    private static readonly Guid Window = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly SpellCardRow Counter = new(Guid.NewGuid(), "Spill the Tea", "R", "CARD", "common", "", null, null);
    private static readonly SpellCardRow Action = new(Guid.NewGuid(), "Six Sugars", "A", "OPPONENT", "common", "", null, null);
    private static readonly SpellCardRow Courage = new(Guid.NewGuid(), "Liquid Courage", "A", "OPPONENT", "rare", "", null, null);
    private static readonly string[] Players = ["p-a", "p-b", "p-c", "p-d"];
    private static readonly OpenWindow Open = new(Window, 0);

    private static JsonElement? J(string json) => JsonDocument.Parse(json).RootElement;

    private static string Code(System.Action act) => Assert.Throws<CommandRefusal>(act).Code;

    /// <summary>A closed Layer-0 round of four, its window open since <paramref name="pollStarted"/>.</summary>
    private static RoundSnapshot Snapshot(
        IEnumerable<string>? reactionHolders = null, IEnumerable<string>? actionHolders = null,
        IEnumerable<ReactionPassRow>? passes = null, IEnumerable<ReactionSkipVoteRow>? votes = null,
        IEnumerable<string>? excluded = null, IEnumerable<SpellCastRow>? casts = null, IEnumerable<ActiveEffectRow>? effects = null,
        IEnumerable<RollRow>? rolls = null, int layer = 0, int pollRound = 1, DateTimeOffset? pollStarted = null, string status = "open",
        IEnumerable<string>? participants = null)
    {
        var gone = (excluded ?? []).ToHashSet();
        var decks = (reactionHolders ?? []).Select(p => new DeckInstanceRow(Guid.NewGuid(), Counter.Id, "held", p))
            .Concat((actionHolders ?? []).Select(p => new DeckInstanceRow(Guid.NewGuid(), Action.Id, "held", p)));
        return new RoundSnapshot(
            Room, Now, [new RoomRow(Room, false)],
            [
                new RoundRow(PrevRound, Room, "p-a", "resolved", Now.AddHours(-2), Now.AddHours(-1), Now.AddHours(-2), "p-a", 1, 0, 0, 0, [], null, null, null),
                new RoundRow(Round, Room, "p-a", "closed", Now.AddMinutes(-5), null, Now.AddMinutes(-4), null, null, layer, 0, 0, [], null, null, null),
            ],
            [
                .. (participants ?? Players).Select(p => new RoundParticipantRow(Round, p, Now, gone.Contains(p) ? Now : null)),
                .. Players.Select(p => new RoundParticipantRow(PrevRound, p, Now, null)),
            ],
            [], [.. rolls ?? Players.Select(p => Roll(p, 10))], [.. casts ?? []], [.. effects ?? []], [.. decks], [Counter, Action, Courage], [],
            [.. Players.Select(p => new RoomPlayerRow(Room, p, 0))], [],
            [new SnapWindow(Window, Round, 0, status, pollRound, Now.AddMinutes(-3), pollStarted ?? Now.AddMinutes(-1))],
            [.. passes ?? []], [.. votes ?? []]);
    }

    private static RollRow Roll(string player, int value) => new(Round, player, 0, value, "app", 0, Now, null, false, 0);

    private static ReactionPassRow Passed(string player, int poll = 1, string reason = "pass") => new(Window, poll, player, reason);

    private static (SpellCastRow Gift, ActiveEffectRow Token) Token(string recipient)
    {
        var gift = new SpellCastRow(Guid.NewGuid(), PrevRound, "p-c", Guid.NewGuid(), recipient, false, "courage_token", J("""{"dice": "1d6"}"""), null,
            Now.AddHours(-2), null, false, 1, "TARGET", null, null, null, null, 0, null);
        var token = new ActiveEffectRow(Guid.NewGuid(), Room, recipient, "p-c", gift.Id, Courage.Id, "courage_token", J("""{"dice": "1d6"}""")!.Value,
            null, Now.AddHours(-2), false, null);
        return (gift, token);
    }

    // ---- _is_reaction_source

    [Fact]
    public void A_Reaction_card_holder_is_a_Reaction_Source_and_an_Action_card_holder_is_not()
    {
        var s = Snapshot(reactionHolders: ["p-a"], actionHolders: ["p-b"]);
        Assert.True(ReactionWindows.IsReactionSource(s, Round, "p-a"));
        Assert.False(ReactionWindows.IsReactionSource(s, Round, "p-b"));
        Assert.False(ReactionWindows.IsReactionSource(s, Round, null));
        Assert.Equal(1, ReactionWindows.EligibleCount(s, Round));
    }

    [Fact]
    public void A_stall_excluded_holder_or_a_spectator_is_never_a_Reaction_Source()
    {
        // Issue #463 (stall-timeout.test.ts row for slice 7, the predicate half).
        var s = Snapshot(reactionHolders: ["p-a", "p-z"], excluded: ["p-a"]);
        Assert.False(ReactionWindows.IsReactionSource(s, Round, "p-a"));
        Assert.False(ReactionWindows.IsReactionSource(s, Round, "p-z"));
        Assert.Equal(0, ReactionWindows.EligibleCount(s, Round));
    }

    [Fact]
    public void An_unspent_Courage_Token_counts_only_at_Layer_0_with_a_Layer_0_roll()
    {
        var (gift, token) = Token("p-b");
        Assert.True(ReactionWindows.IsReactionSource(Snapshot(casts: [gift], effects: [token]), Round, "p-b"));
        Assert.False(ReactionWindows.IsReactionSource(Snapshot(casts: [gift], effects: [token], layer: 1), Round, "p-b"));
        Assert.False(ReactionWindows.IsReactionSource(
            Snapshot(casts: [gift], effects: [token], rolls: [Roll("p-a", 3)]), Round, "p-b"));
    }

    [Fact]
    public void A_spent_Courage_Token_is_no_longer_a_Reaction_Source()
    {
        var (gift, token) = Token("p-b");
        var spend = new SpellCastRow(Guid.NewGuid(), Round, "p-b", gift.CardInstanceId, "p-b", false, "dice_modifier", J("""{"dice": "1d6"}"""), null,
            Now, Window, false, 2, "CASTER", J($$"""{"courage_token_cast_id": "{{gift.Id}}"}"""), null, null, null, 0, null);
        Assert.False(ReactionWindows.IsReactionSource(Snapshot(casts: [gift, spend], effects: [token]), Round, "p-b"));
    }

    // ---- pass_reaction_window

    [Fact]
    public void A_pass_records_the_poll_round_and_closes_once_every_Reaction_Source_has_passed()
    {
        var s = Snapshot(reactionHolders: ["p-a", "p-b"], pollRound: 2);

        var first = ReactionWindows.Pass(s, Round, "p-a", Open);
        Assert.False(first.Result);
        Assert.Equal(new InsertReactionPasses(Window, 2, ["p-a"], "pass"), Assert.Single(first.Writes), new PassesComparer());
        Assert.Equal("room-changed", Assert.Single(first.Events).Name);

        var last = ReactionWindows.Pass(Snapshot(reactionHolders: ["p-a", "p-b"], pollRound: 2, passes: [Passed("p-a", 2)]), Round, "p-b", Open);
        Assert.True(last.Result);
        Assert.Equal(new CloseReactionWindow(Window), last.Writes[^1]);
    }

    [Fact]
    public void A_pass_from_an_earlier_poll_round_does_not_count()
    {
        var s = Snapshot(reactionHolders: ["p-a", "p-b"], pollRound: 2, passes: [Passed("p-a", 1)]);
        Assert.False(ReactionWindows.Pass(s, Round, "p-b", Open).Result);
    }

    [Fact]
    public void A_repeat_pass_writes_nothing_and_a_spectators_pass_is_recorded_but_does_not_count()
    {
        var s = Snapshot(reactionHolders: ["p-a", "p-b"], passes: [Passed("p-a")]);
        var again = ReactionWindows.Pass(s, Round, "p-a", Open);
        Assert.Empty(again.Writes);
        Assert.Empty(again.Events);

        var spectator = ReactionWindows.Pass(s, Round, "p-z", Open);
        Assert.False(spectator.Result);
        Assert.IsType<InsertReactionPasses>(Assert.Single(spectator.Writes));
    }

    [Fact]
    public void A_pass_with_nobody_eligible_closes_the_window()
    {
        var d = ReactionWindows.Pass(Snapshot(), Round, "p-a", Open);
        Assert.True(d.Result);
        Assert.Equal(new CloseReactionWindow(Window), d.Writes[^1]);
    }

    [Fact]
    public void A_pass_needs_an_open_window()
    {
        Assert.Equal("no_open_reaction_window", Code(() => ReactionWindows.Pass(Snapshot(), Round, "p-a", null)));
        Assert.Equal("no_open_reaction_window", Code(() => ReactionWindows.Pass(null, Round, "p-a", Open)));
    }

    [Fact]
    public void A_compelled_Reaction_holder_cannot_pass_the_Layer_0_window()
    {
        // brewmageddon.test.ts (parity audit row, the pass half; the cast half is slice 6b).
        var instance = Guid.NewGuid();
        var bm = new SpellCastRow(Guid.NewGuid(), Round, "p-c", Guid.NewGuid(), null, false, "compel_cast", J("{}"), null, Now.AddMinutes(-4),
            null, false, 1, "TABLE", J($$"""{"compelled": [{"player_id": "p-a", "card_instance_id": "{{instance}}", "casting_time": "R"}]}"""),
            null, null, null, 0, null);
        var s = Snapshot(reactionHolders: ["p-a"], casts: [bm]);
        Assert.Equal("compelled_cast_required", Code(() => ReactionWindows.Pass(s, Round, "p-a", Open)));
        Assert.False(ReactionWindows.Pass(s, Round, "p-b", Open).Result);

        // Once they have cast it, they may pass.
        var answered = new SpellCastRow(Guid.NewGuid(), Round, "p-a", instance, null, false, "counter", J("{}"), null, Now,
            Window, false, 2, "CARD", J($$"""{"compelled_by": "{{bm.Id}}"}"""), null, null, null, 0, null);
        Assert.True(ReactionWindows.Pass(Snapshot(reactionHolders: ["p-a"], casts: [bm, answered]), Round, "p-a", Open).Result);
    }

    // ---- vote_skip_reaction_window

    [Fact]
    public void Rejects_a_vote_inside_the_30_second_grace_period()
    {
        // reaction-window-skip-vote.test.ts (parity audit row for slice 6).
        var s = Snapshot(reactionHolders: ["p-a"], pollStarted: Now.AddSeconds(-29));
        Assert.Equal("skip_vote_too_early", Code(() => ReactionWindows.VoteSkip(s, Round, "p-b", Open)));
        var ok = Snapshot(reactionHolders: ["p-a"], pollStarted: Now.AddSeconds(-30));
        Assert.IsType<InsertSkipVote>(ReactionWindows.VoteSkip(ok, Round, "p-b", Open).Writes[0]);
    }

    [Fact]
    public void The_player_being_waited_on_a_spectator_and_a_stall_excluded_participant_cant_vote()
    {
        // reaction-window-skip-vote.test.ts (parity audit row for slice 6).
        var s = Snapshot(reactionHolders: ["p-a"], excluded: ["p-c"]);
        Assert.Equal("skip_vote_not_allowed", Code(() => ReactionWindows.VoteSkip(s, Round, "p-a", Open)));
        Assert.Equal("skip_vote_not_allowed", Code(() => ReactionWindows.VoteSkip(s, Round, "p-z", Open)));
        Assert.Equal("skip_vote_not_allowed", Code(() => ReactionWindows.VoteSkip(s, Round, "p-c", Open)));
        Assert.Equal("no_open_reaction_window", Code(() => ReactionWindows.VoteSkip(s, Round, "p-b", null)));
    }

    [Fact]
    public void Four_participants_one_waited_on_the_first_vote_does_not_skip_the_second_does_and_a_repeat_is_a_no_op()
    {
        // reaction-window-skip-vote.test.ts (parity audit row for slice 6). Threshold ceil(4/2) = 2.
        var s = Snapshot(reactionHolders: ["p-a"]);
        Assert.Equal(2, ReactionWindows.SkipThreshold(s, Round));

        var first = ReactionWindows.VoteSkip(s, Round, "p-b", Open);
        Assert.False(first.Result);
        Assert.Equal(new InsertSkipVote(Window, 1, "p-b"), Assert.Single(first.Writes));

        var voted = Snapshot(reactionHolders: ["p-a"], votes: [new(Window, 1, "p-b")]);
        var repeat = ReactionWindows.VoteSkip(voted, Round, "p-b", Open);
        Assert.False(repeat.Result);
        Assert.Empty(repeat.Writes);

        var second = ReactionWindows.VoteSkip(voted, Round, "p-c", Open);
        Assert.True(second.Result);
        Assert.Equal(new InsertSkipVote(Window, 1, "p-c"), second.Writes[0]);
        Assert.Equal(new InsertReactionPasses(Window, 1, ["p-a"], "vote"), second.Writes[1], new PassesComparer());
        Assert.Equal(new CloseReactionWindow(Window), second.Writes[2]);
    }

    [Fact]
    public void A_chained_bump_discards_the_votes_so_far_and_restarts_the_grace_period()
    {
        // reaction-window-skip-vote.test.ts (parity audit row for slice 6): votes are scoped to the poll round.
        var bumped = Snapshot(reactionHolders: ["p-a"], pollRound: 2, votes: [new(Window, 1, "p-b")], pollStarted: Now.AddSeconds(-5));
        Assert.Equal("skip_vote_too_early", Code(() => ReactionWindows.VoteSkip(bumped, Round, "p-c", Open)));

        var later = Snapshot(reactionHolders: ["p-a"], pollRound: 2, votes: [new(Window, 1, "p-b")]);
        var d = ReactionWindows.VoteSkip(later, Round, "p-c", Open);
        Assert.False(d.Result);
        Assert.Equal(new InsertSkipVote(Window, 2, "p-c"), Assert.Single(d.Writes));
    }

    [Fact]
    public void A_Skip_vote_counts_an_unspent_token_holder_as_someone_being_waited_on()
    {
        // liquid-courage.test.ts (parity audit row for slice 6).
        var (gift, token) = Token("p-b");
        var s = Snapshot(casts: [gift], effects: [token]);
        Assert.Equal(["p-b"], ReactionWindows.WaitingOn(s, Round, s.Windows[0]));
        Assert.Equal("skip_vote_not_allowed", Code(() => ReactionWindows.VoteSkip(s, Round, "p-b", Open)));
    }

    // ---- time_out_reaction_window

    [Fact]
    public void The_backstop_auto_passes_everyone_still_waited_on_in_ordinal_order_and_closes()
    {
        var s = Snapshot(reactionHolders: ["p-c", "p-a", "p-b"], passes: [Passed("p-b")]);
        var d = ReactionWindows.TimeOut(s, Round, Open);
        Assert.Equal(["p-a", "p-c"], d.Result);
        // Nobody owes Brewmageddon a Reaction cast, so nobody forfeits (_forfeit_compelled_card found nothing).
        Assert.Empty(d.Writes.OfType<ForfeitCompelledCard>());
        Assert.Equal(new InsertReactionPasses(Window, 1, ["p-a", "p-c"], "timeout"), d.Writes.OfType<InsertReactionPasses>().Single(), new PassesComparer());
        Assert.Equal(new CloseReactionWindow(Window), d.Writes[^1]);
    }

    [Fact]
    public void The_backstop_with_no_open_window_does_nothing()
    {
        var d = ReactionWindows.TimeOut(Snapshot(), Round, null);
        Assert.Empty(d.Result);
        Assert.Empty(d.Writes);
        Assert.Empty(d.Events);
    }

    // ---- stall recovery close, and the chaining bump

    [Fact]
    public void Stall_recovery_closes_an_open_window_only_while_nobody_has_a_Reaction_Source()
    {
        Assert.Equal(new CloseReactionWindow(Window), Assert.Single(ReactionWindows.CloseIfNoSources(Snapshot(), Round, Window).Writes));
        Assert.Empty(ReactionWindows.CloseIfNoSources(Snapshot(reactionHolders: ["p-a"]), Round, Window).Writes);
        Assert.Empty(ReactionWindows.CloseIfNoSources(Snapshot(status: "closed"), Round, Window).Writes);
        Assert.Empty(ReactionWindows.CloseIfNoSources(Snapshot(), Guid.NewGuid(), Window).Writes);
    }

    [Fact]
    public void The_chaining_bump_closes_the_window_when_nobody_is_left()
    {
        Assert.Equal<Write>([new BumpReactionPoll(Window)], ReactionWindows.ReopenOrClosePoll(Snapshot(reactionHolders: ["p-a"]), Round, Window));
        Assert.Equal<Write>([new BumpReactionPoll(Window), new CloseReactionWindow(Window)], ReactionWindows.ReopenOrClosePoll(Snapshot(), Round, Window));
    }

    // ---- the room view's reads

    [Fact]
    public void The_view_shows_the_viewers_eligibility_their_pass_who_is_waited_on_and_the_Skip_vote()
    {
        var s = Snapshot(reactionHolders: ["p-a", "p-b"], passes: [Passed("p-a")], votes: [new(Window, 1, "p-c")]);
        s = s with { RoomPlayers = [new(Room, "p-a", 0), new(Room, "p-b", 0), new(Room, "p-c", 0)] };
        var extras = new ViewExtras(
            [new("p-a", "Zed", null, null, false), new("p-b", null, "bob@x", null, false), new("p-c", "Cat", null, null, false)],
            null, null, [], null, null);

        var a = RoomViewProjector.Project(s, 1, "p-a", extras).Viewer.Reaction!;
        Assert.Equal((Window, 0, 1, true, true), (a.WindowId, a.Layer, a.PollRound, a.Eligible, a.AlreadyPassed));
        Assert.Equal([new PendingPlayerRow("p-b", "bob@x")], a.PendingPlayers);
        Assert.Equal(new SkipVoteRow(Now.AddMinutes(-1), 1, 2, false, true, false), a.SkipVote);

        var c = RoomViewProjector.Project(s, 1, "p-c", extras).Viewer.Reaction!;
        Assert.Equal((false, false), (c.Eligible, c.AlreadyPassed));
        Assert.Equal((true, true, false), (c.SkipVote!.HasVoted, c.SkipVote.CanVote, c.SkipVote.WaitedOn));

        var b = RoomViewProjector.Project(s, 1, "p-b", extras).Viewer.Reaction!;
        Assert.Equal((false, true), (b.SkipVote!.CanVote, b.SkipVote.WaitedOn));
    }

    [Fact]
    public void The_view_has_no_window_once_it_closes_or_while_the_round_is_open()
    {
        var extras = new ViewExtras([], null, null, [], null, null);
        var closed = Snapshot(status: "closed") with { RoomPlayers = [new(Room, "p-a", 0)] };
        Assert.Null(RoomViewProjector.Project(closed, 1, "p-a", extras).Viewer.Reaction);

        var s = Snapshot();
        var open = s with
        {
            RoomPlayers = [new(Room, "p-a", 0)],
            Rounds = [.. s.Rounds.Select(r => r.Id == Round ? r with { Status = "open" } : r)],
        };
        Assert.Null(RoomViewProjector.Project(open, 1, "p-a", extras).Viewer.Reaction);
    }

    /// <summary>Records holding lists compare by reference; compare the list by value.</summary>
    private sealed class PassesComparer : IEqualityComparer<Write>
    {
        public bool Equals(Write? x, Write? y) =>
            x is InsertReactionPasses a && y is InsertReactionPasses b
                ? (a.WindowId, a.PollRound, a.Reason) == (b.WindowId, b.PollRound, b.Reason) && a.PlayerIds.SequenceEqual(b.PlayerIds)
                : object.Equals(x, y);

        public int GetHashCode(Write obj) => 0;
    }
}
