using System.Text.Json;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;
using SnapWindow = RollForBrew.Domain.Snapshot.ReactionWindowRow;

namespace RollForBrew.Tests;

/// <summary>Seam 1 for #561: the stall clock as a pure read of the snapshot and an injected
/// <c>dbNow</c>, ported from enforceStallTimeout and auto_decline_stalled_round_replays, and what
/// applying each action writes. The same clock runs against real Postgres, through the room view,
/// in <see cref="StallCheckHttpTests"/>.</summary>
public class StallCheckTests
{
    private static readonly Guid Room = Guid.NewGuid();
    private static readonly Guid OtherRoom = Guid.NewGuid();
    private static readonly Guid Round = Guid.NewGuid();
    private static readonly Guid PrevRound = Guid.NewGuid();
    private static readonly Guid Window = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly SpellCardRow Counter = new(Guid.NewGuid(), "Spill the Tea", "R", "CARD", "common", "", null, null);
    private static readonly string[] Players = ["p-a", "p-b", "p-c"];

    private static JsonElement? J(string json) => JsonDocument.Parse(json).RootElement;

    private static DateTimeOffset Ago(double minutes) => Now.AddMinutes(-minutes);

    /// <summary>A round of three in <see cref="Room"/>, closed (or started, while open)
    /// <paramref name="closedMinutesAgo"/> minutes ago.</summary>
    private static RoundSnapshot Snapshot(
        string status = "closed", double closedMinutesAgo = 6, int layer = 0, IEnumerable<RollRow>? rolls = null,
        IEnumerable<SpellCastRow>? casts = null, IEnumerable<SnapWindow>? windows = null,
        IEnumerable<string>? reactionHolders = null, IEnumerable<RoundLayerParticipantRow>? layerParticipants = null,
        IEnumerable<PendingRoundReplayRow>? replays = null, IEnumerable<string>? excluded = null)
    {
        var gone = (excluded ?? []).ToHashSet();
        var at = Ago(closedMinutesAgo);
        return new RoundSnapshot(
            Room, Now, [new RoomRow(Room, false)],
            [
                new RoundRow(PrevRound, Room, "p-a", "resolved", Ago(60), Ago(50), Ago(55), "p-a", 1, 0, 0, 0, [], null, null, null),
                new RoundRow(Round, Room, "p-a", status, at, null, status == "open" ? null : at, null, null, layer, 0, 0, [], null, null, null),
            ],
            [.. Players.Select(p => new RoundParticipantRow(Round, p, at, gone.Contains(p) ? at : null))],
            [.. layerParticipants ?? []], [.. rolls ?? []], [.. casts ?? []], [],
            [.. (reactionHolders ?? []).Select(p => new DeckInstanceRow(Guid.NewGuid(), Counter.Id, "held", p))],
            [Counter], [], [.. Players.Select(p => new RoomPlayerRow(Room, p, 0))], [],
            [.. windows ?? []], [], [], [.. replays ?? []]);
    }

    private static RollRow Roll(string player, int value, int layer = 0) => new(Round, player, layer, value, "app", 0, Now, null, false, 0);

    private static RollRow[] AllRolled() => [Roll("p-a", 9), Roll("p-b", 4), Roll("p-c", 15)];

    private static SpellCastRow Cast(string kind, string caster = "p-c", string? target = "p-b", string inputs = "{}",
        string parameters = "{}", bool targetPending = false, DateTimeOffset? at = null, Guid? instance = null, Guid? window = null) =>
        new(Guid.NewGuid(), Round, caster, instance ?? Guid.NewGuid(), target, targetPending, kind, J(parameters), null, at ?? Ago(6),
            window, false, 1, "TARGET", J(inputs), null, null, null, 0, null);

    /// <summary>Brewmageddon compelling <paramref name="player"/>'s held card at Action time.</summary>
    private static SpellCastRow Compel(string player, Guid instance) =>
        Cast("compel_cast", caster: "p-a", target: null,
            inputs: $$"""{"compelled": [{"player_id": "{{player}}", "casting_time": "A", "card_instance_id": "{{instance}}"}]}""");

    private static SnapWindow OpenWindow(double pollMinutesAgo) =>
        new(Window, Round, 0, "open", 1, Ago(pollMinutesAgo), Ago(pollMinutesAgo));

    // ---- open rounds

    [Fact]
    public void An_open_round_is_cancelled_five_minutes_after_it_started_and_not_before()
    {
        Assert.Null(StallCheck.Check(Snapshot("open", closedMinutesAgo: 4.99), Now));
        Assert.Equal(new CancelStalledRound(Round), StallCheck.Check(Snapshot("open", closedMinutesAgo: 5), Now));
    }

    [Fact]
    public void A_room_with_no_active_round_has_nothing_to_enforce()
    {
        Assert.Null(StallCheck.Check(Snapshot("resolved"), Now));
        Assert.Null(StallCheck.Check(Snapshot("cancelled"), Now));
    }

    [Fact]
    public void The_clock_is_the_injected_db_now_not_the_snapshot_time()
    {
        var s = Snapshot("open", closedMinutesAgo: 1);
        Assert.Null(StallCheck.Check(s, Now));
        Assert.Equal(new CancelStalledRound(Round), StallCheck.Check(s, Now.AddMinutes(4)));
    }

    // ---- Layer 0 rolling

    [Fact]
    public void Layer_zero_excludes_the_players_who_never_rolled()
    {
        var s = Snapshot(rolls: [Roll("p-a", 9), Roll("p-b", 4)]);

        var action = Assert.IsType<ExcludeStalledRollers>(StallCheck.Check(s, Now));
        Assert.Equal(0, action.Layer);
        Assert.Equal(["p-c"], action.PlayerIds);
        Assert.False(action.CancelsRound);
        Assert.True(action.Advances);
    }

    [Fact]
    public void Layer_zero_cancels_when_fewer_than_two_would_be_left()
    {
        var action = Assert.IsType<ExcludeStalledRollers>(StallCheck.Check(Snapshot(rolls: [Roll("p-a", 9)]), Now));
        Assert.Equal(["p-b", "p-c"], action.PlayerIds);
        Assert.True(action.CancelsRound);
        Assert.False(action.Advances);
    }

    [Fact]
    public void Layer_zero_waits_five_minutes_from_close()
    {
        Assert.Null(StallCheck.Check(Snapshot(closedMinutesAgo: 4.9, rolls: [Roll("p-a", 9)]), Now));
    }

    [Fact]
    public void A_closed_layer_zero_window_restarts_the_roll_clock()
    {
        var closed = new SnapWindow(Window, Round, 0, "closed", 1, Ago(9), Ago(9), ClosedAt: Ago(2));
        Assert.Null(StallCheck.Check(Snapshot(closedMinutesAgo: 10, rolls: [Roll("p-a", 9)], windows: [closed]), Now));
        Assert.IsType<ExcludeStalledRollers>(StallCheck.Check(Snapshot(closedMinutesAgo: 10, rolls: [Roll("p-a", 9)], windows: [closed]), Now.AddMinutes(3)));
    }

    // ---- the Compelled Cast step (checked first)

    [Fact]
    public void An_owed_compelled_action_cast_is_forfeited_five_minutes_after_close_before_anyone_is_excluded()
    {
        var instance = Guid.NewGuid();
        var s = Snapshot(casts: [Compel("p-b", instance)]);

        Assert.Equal(new ForfeitStalledCompelledCasts(Round, ["p-b"]), StallCheck.Check(s, Now), new ActionComparer());
        Assert.Null(StallCheck.Check(Snapshot(closedMinutesAgo: 4, casts: [Compel("p-b", instance)]), Now));
    }

    [Fact]
    public void The_layer_zero_clock_runs_from_the_end_of_the_compelled_step()
    {
        var instance = Guid.NewGuid();
        var compel = Compel("p-b", instance);
        var answered = Cast("flat_modifier", caster: "p-b", instance: instance, at: Ago(2),
            inputs: $$"""{"compelled_by": "{{compel.Id}}"}""");

        Assert.Null(StallCheck.Check(Snapshot(closedMinutesAgo: 10, casts: [compel, answered]), Now));
        Assert.IsType<ExcludeStalledRollers>(StallCheck.Check(Snapshot(closedMinutesAgo: 10, casts: [compel, answered]), Now.AddMinutes(3)));
    }

    // ---- Layer 0 holds once everyone rolled

    [Fact]
    public void Everyone_rolled_releases_every_layer_zero_hold_in_one_action()
    {
        var die = Cast("dice_modifier", parameters: """{"dice": "2d4", "sign": 1}""");
        var deferred = Cast("forced_reroll", target: null, targetPending: true);
        var s = Snapshot(rolls: AllRolled(), casts: [die, deferred]);

        var action = Assert.IsType<ReleaseStalledHolds>(StallCheck.Check(s, Now));
        Assert.Equal([die.Id], action.PendingDieCastIds);
        Assert.Equal([deferred.Id], action.DeferredTargetCastIds);
        Assert.Empty(action.RevoltCastIds);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    public void A_revolt_pick_is_abandoned_five_minutes_after_it_was_asked_for(int minutes, bool abandoned)
    {
        var revolt = Cast("tea_maker_override", target: null, parameters: """{"picker": "lowest_roller"}""",
            inputs: $$"""{"revolt_picker": "p-a", "revolt_pick_since": "{{Now:O}}"}""");
        var action = StallCheck.Check(Snapshot(rolls: AllRolled(), casts: [revolt]), Now.AddMinutes(minutes));
        if (abandoned) Assert.Equal([revolt.Id], Assert.IsType<ReleaseStalledHolds>(action).RevoltCastIds);
        else Assert.Null(action);
    }

    [Fact]
    public void A_resolved_die_an_abandoned_target_and_a_made_pick_hold_nothing()
    {
        var die = Cast("dice_modifier", parameters: """{"dice": "2d4"}""", inputs: """{"dice_roll": 5}""");
        var picked = Cast("tea_maker_override", target: "p-a", parameters: """{"picker": "lowest_roller"}""");
        var abandoned = Cast("tea_maker_override", target: null, parameters: """{"picker": "lowest_roller"}""",
            inputs: """{"revolt_picker": "p-a", "revolt_pick_abandoned": true}""");
        Assert.Null(StallCheck.Check(Snapshot(rolls: AllRolled(), casts: [die, picked, abandoned]), Now));
    }

    [Fact]
    public void An_open_window_with_no_reaction_source_left_is_recovered()
    {
        var s = Snapshot(rolls: AllRolled(), windows: [OpenWindow(1)]);
        Assert.Equal(new RecoverReactionWindow(Round, Window), StallCheck.Check(s, Now));
    }

    [Fact]
    public void An_open_window_times_out_five_minutes_into_its_poll_round()
    {
        Assert.Null(StallCheck.Check(Snapshot(rolls: AllRolled(), windows: [OpenWindow(4.9)], reactionHolders: ["p-b"]), Now));
        Assert.Equal(new TimeOutStalledReactionWindow(Round, Window),
            StallCheck.Check(Snapshot(rolls: AllRolled(), windows: [OpenWindow(5)], reactionHolders: ["p-b"]), Now));
    }

    // ---- Tie-Break Reroll Layers

    [Fact]
    public void A_tie_layer_excludes_its_non_rollers_from_when_it_was_entered_and_never_cancels()
    {
        var entered = new[] { new RoundLayerParticipantRow(Round, 1, "p-a", Ago(5), null), new RoundLayerParticipantRow(Round, 1, "p-b", Ago(5), null) };
        var s = Snapshot(closedMinutesAgo: 30, layer: 1, rolls: [.. AllRolled(), Roll("p-a", 3, layer: 1)], layerParticipants: entered);

        Assert.Equal(new ExcludeStalledRollers(Round, 1, ["p-b"], false), StallCheck.Check(s, Now), new ActionComparer());
        Assert.Null(StallCheck.Check(s, Now.AddMinutes(-1)));
    }

    // ---- the Round Replay decision

    [Fact]
    public void A_pending_replay_in_this_room_is_auto_declined_after_five_minutes()
    {
        var replay = new PendingRoundReplayRow(PrevRound, Room, "p-a", Ago(5));
        Assert.Equal(new AutoDeclineStalledReplay(PrevRound), StallCheck.Check(Snapshot("resolved", replays: [replay]), Now));
        Assert.Null(StallCheck.Check(Snapshot("resolved", replays: [replay with { CreatedAt = Ago(4) }]), Now));
    }

    [Fact]
    public void Another_rooms_replay_is_left_alone()
    {
        var replay = new PendingRoundReplayRow(Guid.NewGuid(), OtherRoom, "p-a", Ago(30));
        Assert.Null(StallCheck.Check(Snapshot("resolved", replays: [replay]), Now));
    }

    // ---- applying an action under the lock (single-pass)

    [Fact]
    public void Applying_decides_again_and_writes_nothing_when_the_clock_no_longer_fires()
    {
        var d = StallEnforcement.Decide(Snapshot(rolls: AllRolled()), Round, new NoDiceRoller());

        Assert.Empty(d.Writes);
        Assert.Empty(d.Events);
        Assert.Null(d.Result);
    }

    [Fact]
    public void Applying_ignores_an_action_on_another_round()
    {
        var replay = new PendingRoundReplayRow(PrevRound, Room, "p-a", Ago(5));
        var d = StallEnforcement.Decide(Snapshot("resolved", replays: [replay]), Round, new NoDiceRoller());
        Assert.Empty(d.Writes);
    }

    [Fact]
    public void An_exclusion_that_leaves_one_player_cancels_and_does_not_advance()
    {
        var d = StallEnforcement.Decide(Snapshot(rolls: [Roll("p-a", 9)]), Round, new NoDiceRoller());

        Assert.Equal<Write>(
        [
            // Neither owes Brewmageddon a card, so neither exclusion forfeits one.
            new ExcludeParticipant(Round, "p-b", 0),
            new ExcludeParticipant(Round, "p-c", 0),
            new CancelRound(Round),
        ], d.Writes, new WriteComparer());
        Assert.Equal("room-changed", Assert.Single(d.Events).Name);
        Assert.IsType<ExcludeStalledRollers>(d.Result);
    }

    [Fact]
    public void Released_holds_roll_the_die_abandon_the_casts_and_advance_in_one_pass()
    {
        var die = Cast("dice_modifier", parameters: """{"dice": "2d4", "sign": 1}""");
        var deferred = Cast("forced_reroll", target: null, targetPending: true);
        var dice = new ScriptedDieRoller(3, 4);

        var d = StallEnforcement.Decide(Snapshot(rolls: AllRolled(), casts: [die, deferred]), Round, dice);
        Assert.Equal<Write>(
        [
            new SetCastDiceRoll(die.Id, 7),
            new AbandonHeldCasts([deferred.Id], "deferred_target_abandoned", true),
        ], d.Writes.Take(2), new WriteComparer());
        Assert.Equal([4, 4], dice.Requests);
        // Single-pass AdvanceRound opens the window, closes it (no reactors), and resolves in the same decision.
        Assert.Contains(d.Writes, w => w is OpenReactionWindow);
        Assert.Contains(d.Writes, w => w is CloseReactionWindow);
        Assert.Contains(d.Writes, w => w is SetRoundResolution);
        Assert.IsType<ReleaseStalledHolds>(d.Result);
    }

    [Fact]
    public void A_stalled_compelled_step_forfeits_each_owed_player_with_the_stall_reason()
    {
        var instance = Guid.NewGuid();
        var castId = Guid.NewGuid();
        var compel = Compel("p-b", instance);
        var d = StallEnforcement.Decide(Snapshot(casts: [compel]), Round, new NoDiceRoller(), () => castId);
        Assert.Equal<Write>([new ForfeitCompelledCard(castId, Round, "p-b", instance, "A", compel.Id, "stall")], d.Writes, new WriteComparer());
        Assert.IsType<ForfeitStalledCompelledCasts>(d.Result);
    }

    [Fact]
    public void A_timed_out_window_auto_passes_and_finalizes_in_one_pass()
    {
        var s = Snapshot(rolls: AllRolled(), windows: [OpenWindow(6)], reactionHolders: ["p-b"]);

        var d = StallEnforcement.Decide(s, Round, new NoDiceRoller());
        Assert.Contains(d.Writes, w => w is InsertReactionPasses { Reason: "timeout" });
        Assert.Contains(d.Writes, w => w is CloseReactionWindow);
        Assert.Contains(d.Writes, w => w is SetRoundResolution);

        // No open window means the clock has nothing to time out.
        Assert.Empty(StallEnforcement.Decide(s with { ReactionWindows = [] }, Round, new NoDiceRoller()).Writes);
    }

    [Fact]
    public void A_stalled_replay_is_kept_and_cleared_without_advancing()
    {
        var replay = new PendingRoundReplayRow(PrevRound, Room, "p-a", Ago(6));
        var d = StallEnforcement.Decide(Snapshot("resolved", replays: [replay]), PrevRound, new NoDiceRoller());

        Assert.Equal<Write>([new MarkReplayKept(PrevRound), new ClearPendingReplay(PrevRound)], d.Writes);
        Assert.IsType<AutoDeclineStalledReplay>(d.Result);
    }

    /// <summary>Records holding lists compare by reference; these compare their contents.</summary>
    private sealed class ActionComparer : IEqualityComparer<StallAction?>
    {
        public bool Equals(StallAction? x, StallAction? y) => Show(x) == Show(y);
        public int GetHashCode(StallAction? obj) => Show(obj).GetHashCode();
        private static string Show(StallAction? a) => a switch
        {
            null => "null",
            ForfeitStalledCompelledCasts f => $"forfeit {f.RoundId} {string.Join(",", f.PlayerIds)}",
            ExcludeStalledRollers x => $"exclude {x.RoundId} {x.Layer} {string.Join(",", x.PlayerIds)} {x.CancelsRound}",
            _ => a.ToString(),
        };
    }

    private sealed class WriteComparer : IEqualityComparer<Write>
    {
        public bool Equals(Write? x, Write? y) => Show(x) == Show(y);
        public int GetHashCode(Write obj) => Show(obj).GetHashCode();
        private static string Show(Write? w) => w switch
        {
            AbandonHeldCasts a => $"abandon {string.Join(",", a.CastIds)} {a.Flag} {a.ClearTargetPending}",
            _ => w?.ToString() ?? "null",
        };
    }
}
