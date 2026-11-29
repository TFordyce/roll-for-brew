using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>
/// Slice 6a (spec #533, #558): the Reaction Window lifecycle after it opens. These are what
/// pass_reaction_window, vote_skip_reaction_window, time_out_reaction_window,
/// close_reaction_window (stall recovery) and _rr_reopen_or_close_reaction_poll decide, as
/// writes and events. Each one is pure, given the snapshot and the window the endpoint locked.
/// <see cref="IsReactionSource"/> is the one eligibility predicate (a port of
/// <c>_is_reaction_source</c>). Opening the window stays a bridge in <see cref="AdvanceRound"/>.
/// </summary>
public static class ReactionWindows
{
    /// <summary>How long after a poll round starts before anyone may vote to skip it (0114).</summary>
    public static readonly TimeSpan SkipVoteGrace = TimeSpan.FromSeconds(30);

    private static readonly IReadOnlyList<RoomEvent> Changed = [new RoomEvent("room-changed", [])];

    // ---- The predicate and its derived reads

    /// <summary>_is_reaction_source: a round participant who is not stall-excluded, and who holds
    /// a Reaction-timed card, or (only at Layer 0, with a Layer-0 roll) a live, unspent Courage
    /// Token. Every Reaction-eligibility read goes through here.</summary>
    public static bool IsReactionSource(RoundSnapshot s, Guid roundId, string? player) =>
        player is not null && Sources(s, roundId).Contains(player);

    /// <summary>Every participant of <paramref name="roundId"/> for whom <see cref="IsReactionSource"/>
    /// holds. The Courage Token projection is computed once, not once per player.</summary>
    public static IReadOnlySet<string> Sources(RoundSnapshot s, Guid roundId)
    {
        var round = s.Rounds.FirstOrDefault(r => r.Id == roundId);
        var sources = new HashSet<string>(StringComparer.Ordinal);
        if (round is null) return sources;

        HashSet<string>? tokenHolders = null;
        bool HasToken(string player)
        {
            tokenHolders ??= [.. ActiveEffects.AsOf(s, round.RoomId, roundId)
                .Where(e => e.EffectKind == "courage_token").Select(e => e.TargetPlayerId)];
            return tokenHolders.Contains(player);
        }

        foreach (var p in s.RoundParticipants.Where(p => p.RoundId == roundId && p.ExcludedAt is null))
        {
            var source = HoldsUsableReactionCard(s, p.PlayerId)
                || (round.CurrentLayer == 0
                    && s.Rolls.Any(r => r.RoundId == roundId && r.PlayerId == p.PlayerId && r.Layer == 0)
                    && HasToken(p.PlayerId));
            if (source) sources.Add(p.PlayerId);
        }
        return sources;
    }

    /// <summary>holds_usable_reaction_card: a held instance of a Reaction-timed (R) card.</summary>
    private static bool HoldsUsableReactionCard(RoundSnapshot s, string player) =>
        s.DeckInstances.Any(d => d.HeldByPlayer == player && d.Location == "held"
            && s.SpellCards.Any(c => c.Id == d.CardId && c.CastingTime == "R"));

    /// <summary>count_eligible_reaction_holders.</summary>
    public static int EligibleCount(RoundSnapshot s, Guid roundId) => Sources(s, roundId).Count;

    /// <summary>has_passed_reaction_poll.</summary>
    public static bool HasPassed(RoundSnapshot s, Guid windowId, int pollRound, string? player) =>
        s.Passes.Any(p => p.WindowId == windowId && p.PollRound == pollRound && p.PlayerId == player);

    /// <summary>_reaction_window_waiting_on: Reaction Sources who have not passed the window's
    /// current poll round. Ordinal order, where SQL's <c>array_agg(order by)</c> used the collation.</summary>
    public static IReadOnlyList<string> WaitingOn(RoundSnapshot s, Guid roundId, ReactionWindowRow window) =>
        [.. Sources(s, roundId).Where(p => !HasPassed(s, window.Id, window.PollRound, p)).Order(StringComparer.Ordinal)];

    /// <summary>_reaction_skip_threshold: ceil(n/2) over the round's active participants.</summary>
    public static int SkipThreshold(RoundSnapshot s, Guid roundId) =>
        (int)Math.Ceiling(s.RoundParticipants.Count(p => p.RoundId == roundId && p.ExcludedAt is null) / 2.0);

    /// <summary>The round's newest open window, as every SQL read picked it (<c>order by opened_at desc</c>).</summary>
    public static ReactionWindowRow? NewestOpen(RoundSnapshot s, Guid roundId) =>
        s.Windows.Where(w => w.RoundId == roundId && w.Status == "open").OrderByDescending(w => w.OpenedAt).FirstOrDefault();

    private static bool IsActiveParticipant(RoundSnapshot s, Guid roundId, string player) =>
        s.RoundParticipants.Any(p => p.RoundId == roundId && p.PlayerId == player && p.ExcludedAt is null);

    /// <summary>The snapshot row of the window the endpoint locked. The lock was taken before the
    /// snapshot loaded, so the row is there; null means no window was open.</summary>
    private static ReactionWindowRow? Locked(RoundSnapshot? s, OpenWindow? window) =>
        window is null || s is null ? null : s.Windows.FirstOrDefault(w => w.Id == window.Id);

    // ---- Commands

    /// <summary>pass_reaction_window: the caller passes the current poll round. The window closes
    /// once every Reaction Source has passed it. The result is whether it closed.</summary>
    public static Decision<bool> Pass(RoundSnapshot? s, Guid roundId, string player, OpenWindow? open)
    {
        const string fn = "pass_reaction_window";
        var window = Locked(s, open)
            ?? throw new CommandRefusal("no_open_reaction_window", $"{fn}: no open reaction window for this round");
        if (LayerReadiness.OwesCompelledReaction(s!, roundId, player))
            throw new CommandRefusal("compelled_cast_required", $"{fn}: Brewmageddon compels you to play your card");

        var writes = new List<Write>();
        // SQL's insert was `on conflict do nothing`: a repeat pass writes nothing.
        if (!HasPassed(s!, window.Id, window.PollRound, player))
            writes.Add(new InsertReactionPasses(window.Id, window.PollRound, [player], "pass"));

        var sources = Sources(s!, roundId);
        var passed = s!.Passes.Where(p => p.WindowId == window.Id && p.PollRound == window.PollRound)
            .Select(p => p.PlayerId).Append(player).Distinct().Count(sources.Contains);
        var closed = passed >= sources.Count;
        if (closed) writes.Add(new CloseReactionWindow(window.Id));
        return new Decision<bool>(writes, writes.Count > 0 ? Changed : [], closed);
    }

    /// <summary>vote_skip_reaction_window: once the 30-second grace period is over, an active
    /// participant who is not being waited on votes to skip. When the votes reach the threshold,
    /// everyone still waited on is auto-passed and the window closes. The result is whether it closed.</summary>
    public static Decision<bool> VoteSkip(RoundSnapshot? s, Guid roundId, string player, OpenWindow? open)
    {
        const string fn = "vote_skip_reaction_window";
        var window = Locked(s, open)
            ?? throw new CommandRefusal("no_open_reaction_window", $"{fn}: no open reaction window for this round");
        if (s!.DbNow < window.PollRoundStartedAt + SkipVoteGrace)
            throw new CommandRefusal("skip_vote_too_early", $"{fn}: voting opens 30 seconds after the poll round started");
        if (!IsActiveParticipant(s, roundId, player))
            throw new CommandRefusal("skip_vote_not_allowed", $"{fn}: only active round participants can vote");
        if (WaitingOn(s, roundId, window).Contains(player))
            throw new CommandRefusal("skip_vote_not_allowed", $"{fn}: the table is waiting on you; pass or react instead");

        var votes = s.SkipVotes.Where(v => v.WindowId == window.Id && v.PollRound == window.PollRound).Select(v => v.PlayerId).ToHashSet();
        var writes = new List<Write>();
        if (votes.Add(player)) writes.Add(new InsertSkipVote(window.Id, window.PollRound, player));

        if (votes.Count < SkipThreshold(s, roundId))
            return new Decision<bool>(writes, writes.Count > 0 ? Changed : [], false);

        writes.AddRange(AutoPass(s, roundId, window, "vote").Writes);
        return new Decision<bool>(writes, Changed, true);
    }

    /// <summary>time_out_reaction_window: the stall backstop. Auto-passes everyone still waited on
    /// and closes the window. The caller decides the timeout has passed, as before. The result is
    /// who was auto-passed; empty, with no writes, when no window is open.</summary>
    public static Decision<IReadOnlyList<string>> TimeOut(RoundSnapshot? s, Guid roundId, OpenWindow? open)
    {
        if (Locked(s, open) is not { } window) return new Decision<IReadOnlyList<string>>([], [], []);
        var (writes, players) = AutoPass(s!, roundId, window, "timeout");
        return new Decision<IReadOnlyList<string>>(writes, Changed, players);
    }

    /// <summary>_auto_pass_reaction_window: a compelled Reaction holder forfeits (a bridge, because
    /// stall exclusion in SQL calls it too), every waited-on player gets a pass row with the reason,
    /// and the window closes.</summary>
    private static (IReadOnlyList<Write> Writes, IReadOnlyList<string> Players) AutoPass(
        RoundSnapshot s, Guid roundId, ReactionWindowRow window, string reason)
    {
        var players = WaitingOn(s, roundId, window);
        var writes = new List<Write>();
        foreach (var p in players) writes.Add(new Bridge("_forfeit_compelled_card", roundId, p, reason));
        if (players.Count > 0) writes.Add(new InsertReactionPasses(window.Id, window.PollRound, players, reason));
        writes.Add(new CloseReactionWindow(window.Id));
        return (writes, players);
    }

    /// <summary>Stall recovery's close (close_reaction_window as enforceStallTimeout called it):
    /// closes <paramref name="windowId"/> only while it is open in this round and nobody has a
    /// Reaction Source. SQL closed unconditionally and left that check to the caller. The result
    /// is whether this call closed it.</summary>
    public static Decision<bool> CloseIfNoSources(RoundSnapshot? s, Guid roundId, Guid windowId)
    {
        var window = s?.Windows.FirstOrDefault(w => w.Id == windowId && w.RoundId == roundId);
        if (window is null || window.Status != "open" || EligibleCount(s!, roundId) > 0)
            return new Decision<bool>([], [], false);
        return new Decision<bool>([new CloseReactionWindow(window.Id)], Changed, true);
    }

    /// <summary>_rr_reopen_or_close_reaction_poll: a chaining bump starts a new poll round (and
    /// restarts its clock), and the window closes if nobody is left with a Reaction Source.
    /// <paramref name="s"/> must already show the write that triggered the bump.</summary>
    public static IReadOnlyList<Write> ReopenOrClosePoll(RoundSnapshot s, Guid roundId, Guid windowId) =>
        EligibleCount(s, roundId) == 0
            ? [new BumpReactionPoll(windowId), new CloseReactionWindow(windowId)]
            : [new BumpReactionPoll(windowId)];
}
