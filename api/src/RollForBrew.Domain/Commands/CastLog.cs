using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>Settles which of a round's cards were cancelled, before any of them touches the dice (#724). A reaction only
/// marks the row it named, and that can still be overturned until the window closes.</summary>
internal static class CastLog
{
    public static IReadOnlyList<Write> Settle(RoundSnapshot s, Guid roundId)
    {
        var clr = RoundQueries.CastLogResolution(s, roundId);
        if (clr.Count == 0) return [];
        var negatedCards = clr.Select(r => r.VictimGroup).Where(g => RoundQueries.IsGroupCountered(clr, g)).ToHashSet();
        return [.. s.SpellCasts
            .Where(c => c.RoundId == roundId && !c.CastInputs.Has("courage_token_cast_id"))
            .Select(c => (Cast: c, Negated: RoundQueries.IsNegated(c.Id, c.CardInstanceId, c.Negated, negatedCards, clr)))
            .Where(x => x.Negated != x.Cast.Negated)
            .Select(x => new UpdateCastFlags(WorkingCast.From(x.Cast).Flags() with { Negated = x.Negated }))];
    }
}
