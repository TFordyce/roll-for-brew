using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

public static class RoundModifiers
{
    /// <summary>Each Layer 0 roller's modifier for the round, cards included, as it stood when
    /// <paramref name="cast"/> was played. Counters count whenever they were played.</summary>
    public static IReadOnlyDictionary<string, decimal> When(RoundSnapshot s, SpellCastRow cast)
    {
        var then = s with
        {
            Rounds = [.. s.Rounds.Select(r => r.Id == cast.RoundId ? r with { CurrentLayer = 0 } : r)],
            SpellCasts = [.. s.SpellCasts.Where(c => c.RoundId != cast.RoundId || c.Seq < cast.Seq || EffectKinds.IsCounter(c.EffectKind))],
        };
        return Evaluator.Preview(then, cast.RoundId).Players!.ToDictionary(p => p.PlayerId, p => p.Composed);
    }
}
