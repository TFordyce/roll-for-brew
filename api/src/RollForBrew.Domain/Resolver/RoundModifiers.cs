using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

/// <summary>What players' modifiers count as part-way through a round, cards included (#725).</summary>
public static class RoundModifiers
{
    public static IReadOnlyDictionary<string, decimal> Now(RoundSnapshot s, Guid roundId) => Evaluator.Modifiers(s, roundId);

    /// <summary>As they stood when <paramref name="cast"/> was played. A counter counts whenever it was played.</summary>
    public static IReadOnlyDictionary<string, decimal> When(RoundSnapshot s, SpellCastRow cast) =>
        Now(s with
        {
            SpellCasts = [.. s.SpellCasts.Where(c => c.RoundId != cast.RoundId || c.Seq < cast.Seq || EffectKinds.IsCounter(c.EffectKind))],
        }, cast.RoundId);
}
