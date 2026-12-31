using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Queries;

/// <summary>Reads the Swap Roll-offs (#707, see GLOSSARY.md) marked on a round's <c>roll_swap</c> cast.</summary>
public static class SwapRolloffs
{
    /// <summary>The <c>cast_inputs</c> key, reused as the Trace step's extra.</summary>
    public const string InputsKey = "swap_rolloffs";

    /// <summary>First to last.</summary>
    public static IReadOnlyList<SwapRolloffLayer> Of(RoundSnapshot s, Guid roundId) =>
        [.. Cast(s, roundId)?.CastInputs.Read<SwapRolloffLayer[]>(InputsKey)?.OrderBy(r => r.Layer) ?? Enumerable.Empty<SwapRolloffLayer>()];

    /// <summary>Null when <paramref name="layer"/> is Layer 0 or a Tie-Break Reroll.</summary>
    public static SwapRolloffLayer? At(RoundSnapshot s, Guid roundId, int layer) =>
        Of(s, roundId).FirstOrDefault(r => r.Layer == layer);

    public static SpellCastRow? Cast(RoundSnapshot s, Guid roundId) =>
        s.SpellCasts.Where(c => c.RoundId == roundId && c.EffectKind == EffectKind.RollSwap.ToWire() && c.CastInputs.Has(InputsKey))
            .OrderBy(c => c.Seq).FirstOrDefault();

    /// <summary>Who of <paramref name="tied"/> the roll-offs so far leave to be swapped. One name settles it.</summary>
    public static IReadOnlyList<string> Contenders(
        RoundSnapshot s, Guid roundId, SwapEnd end, IReadOnlyList<string> tied, IReadOnlyList<SwapRolloffLayer> rolloffs)
    {
        var left = tied;
        foreach (var rolloff in rolloffs.Where(r => r.End == end))
        {
            var rolls = s.Rolls.Where(r => r.RoundId == roundId && r.Layer == rolloff.Layer && left.Contains(r.PlayerId)).ToList();
            if (rolls.Count == 0) continue; // everyone in it was excluded
            var deciding = end == SwapEnd.High ? rolls.Min(r => r.Value) : rolls.Max(r => r.Value);
            left = [.. rolls.Where(r => r.Value == deciding).Select(r => r.PlayerId).Order(StringComparer.Ordinal)];
        }
        return left;
    }
}
