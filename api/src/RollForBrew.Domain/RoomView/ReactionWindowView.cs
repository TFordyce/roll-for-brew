using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.RoomView;

/// <summary>Slice 6a (#558): the viewer's side of the round's open Reaction Window, from the
/// snapshot. It replaces the read bridges get_open_reaction_window,
/// get_reaction_window_pending_players and get_reaction_window_skip_vote. Eligibility is
/// <see cref="ReactionWindows.IsReactionSource"/>, the predicate the commands use.</summary>
public static class ReactionWindowView
{
    public sealed record Reads(ReactionWindowRow? Window, IReadOnlyList<PendingPlayerRow> PendingPlayers, SkipVoteRow? SkipVote);

    private static readonly Reads None = new(null, [], null);

    /// <summary>Only a closed (rolling) round has a window to show, as the SQL bridges were gated.</summary>
    public static Reads For(RoundSnapshot s, RoundRow? active, string viewer, IReadOnlyList<PlayerInfo> players)
    {
        if (active is not { Status: "closed" } || ReactionWindows.NewestOpen(s, active.Id) is not { } w) return None;

        var waiting = ReactionWindows.WaitingOn(s, active.Id, w);
        var window = new ReactionWindowRow(w.Id, w.Layer, w.PollRound,
            ReactionWindows.IsReactionSource(s, active.Id, viewer),
            ReactionWindows.HasPassed(s, w.Id, w.PollRound, viewer));

        var byId = players.ToDictionary(p => p.Id);
        var pending = waiting
            .Select(id => new PendingPlayerRow(id, byId.TryGetValue(id, out var p) ? p.DisplayName ?? p.Email ?? id : id))
            .OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.PlayerId, StringComparer.Ordinal)
            .ToList();

        var votes = s.SkipVotes.Where(v => v.WindowId == w.Id && v.PollRound == w.PollRound).ToList();
        var waitedOn = waiting.Contains(viewer);
        var isActive = s.RoundParticipants.Any(p => p.RoundId == active.Id && p.PlayerId == viewer && p.ExcludedAt is null);
        var skip = new SkipVoteRow(w.PollRoundStartedAt, votes.Count, ReactionWindows.SkipThreshold(s, active.Id),
            votes.Any(v => v.PlayerId == viewer), isActive && !waitedOn, waitedOn);

        return new Reads(window, pending, skip);
    }
}
