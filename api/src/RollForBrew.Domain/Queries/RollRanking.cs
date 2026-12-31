namespace RollForBrew.Domain.Queries;

/// <summary>One player's effective roll entry for <see cref="RollRanking"/>.</summary>
public sealed record RollEntry(string PlayerId, int Roll, decimal Modifier, bool DiceReduced = false);

/// <summary>Who rolled highest and lowest (ADR 0014). Rolls compare by total, except that a natural 20 beats
/// and a natural 1 loses to any other roll. More than one player means a tie.</summary>
public static class RollRanking
{
    public static List<string> Highest(IReadOnlyList<RollEntry> entries) => At(entries, entries.Select(Rank).DefaultIfEmpty().Max());

    public static List<string> Lowest(IReadOnlyList<RollEntry> entries) => At(entries, entries.Select(Rank).DefaultIfEmpty().Min());

    /// <summary>Whoever is second in line for lowest: the lowest too, when more than one player shares it.</summary>
    public static List<string> SecondLowest(IReadOnlyList<RollEntry> entries) =>
        entries.Count < 2 ? [] : At(entries, entries.Select(Rank).Order().ElementAt(1));

    /// <summary>Whether <paramref name="a"/> rolled lower than <paramref name="b"/>. False when they match.</summary>
    public static bool IsLower(RollEntry a, RollEntry b) => Rank(a).CompareTo(Rank(b)) < 0;

    private static List<string> At(IReadOnlyList<RollEntry> entries, (int, decimal) rank) =>
        [.. entries.Where(e => Rank(e) == rank).Select(e => e.PlayerId).Order(StringComparer.Ordinal)];

    // A 1 that a card reduced the die to isn't a natural 1.
    private static (int Natural, decimal Total) Rank(RollEntry e) => e switch
    {
        { Roll: 20 } => (1, 0),
        { Roll: 1, DiceReduced: false } => (-1, 0),
        _ => (0, e.Roll + e.Modifier),
    };
}
