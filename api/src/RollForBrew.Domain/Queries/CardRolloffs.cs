using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Queries;

/// <summary>What Swap Roll-offs and Tea-Maker Roll-offs share: a Layer, marked in a cast's
/// <c>cast_inputs</c>, whose bare d20s settle a card's pick before Layer 0 resolves.</summary>
public static class CardRolloffs
{
    /// <summary>False for Layer 0 and a Tie-Break Reroll.</summary>
    public static bool IsAt(RoundSnapshot s, Guid roundId, int layer) =>
        SwapRolloffs.At(s, roundId, layer) is not null || TeaMakerRolloffs.At(s, roundId, layer) is not null;

    /// <summary>The first cast of the round marked with <paramref name="key"/>.</summary>
    internal static SpellCastRow? MarkedCast(RoundSnapshot s, Guid roundId, string key) =>
        s.SpellCasts.Where(c => c.RoundId == roundId && c.CastInputs.Has(key)).OrderBy(c => c.Seq).FirstOrDefault();

    /// <summary>Who of <paramref name="tied"/> the roll-offs on <paramref name="layers"/> leave. One name settles it.</summary>
    internal static IReadOnlyList<string> Narrow(
        RoundSnapshot s, Guid roundId, IReadOnlyList<string> tied, IEnumerable<int> layers, bool lowestDecides)
    {
        var left = tied;
        foreach (var layer in layers)
        {
            var rolls = s.Rolls.Where(r => r.RoundId == roundId && r.Layer == layer && left.Contains(r.PlayerId)).ToList();
            if (rolls.Count == 0) continue; // everyone in it was excluded
            var deciding = lowestDecides ? rolls.Min(r => r.Value) : rolls.Max(r => r.Value);
            left = [.. rolls.Where(r => r.Value == deciding).Select(r => r.PlayerId).Order(StringComparer.Ordinal)];
        }
        return left;
    }
}
