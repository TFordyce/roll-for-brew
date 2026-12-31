using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

/// <summary>What players' modifiers stand at part-way through a round (#725).</summary>
public static class RoundModifiers
{
    /// <summary>For this round, cards included.</summary>
    public static IReadOnlyDictionary<string, decimal> Now(RoundSnapshot s, Guid roundId) => Evaluator.Modifiers(s, roundId).Modifiers;

    /// <summary>For the rest of the day: what's stored, plus this round's lasting changes, which are only stored once it resolves.</summary>
    public static int ForTheDay(RoundSnapshot s, Guid roundId, string player) =>
        (int)Rules.DayModifier(Evaluator.Modifiers(s, roundId), player);

    /// <summary>As they stood when <paramref name="cast"/> was played. A counter counts whenever it was played.</summary>
    public static IReadOnlyDictionary<string, decimal> When(RoundSnapshot s, SpellCastRow cast) =>
        Now(Then(s, cast), cast.RoundId);

    public static int ForTheDayWhen(RoundSnapshot s, SpellCastRow cast, string player) => ForTheDay(Then(s, cast), cast.RoundId, player);

    private static RoundSnapshot Then(RoundSnapshot s, SpellCastRow cast) => s with
    {
        SpellCasts = [.. s.SpellCasts.Where(c => c.RoundId != cast.RoundId || c.Seq < cast.Seq || EffectKinds.IsCounter(c.EffectKind))],
    };
}
