using RollForBrew.Domain.Protocols;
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

    public static SpellCastRow? Cast(RoundSnapshot s, Guid roundId) => CardRolloffs.MarkedCast(s, roundId, InputsKey);

    /// <summary>Who of <paramref name="tied"/> the roll-offs so far leave to be swapped. One name settles it.</summary>
    public static IReadOnlyList<string> Contenders(
        RoundSnapshot s, Guid roundId, SwapEnd end, IReadOnlyList<string> tied, IReadOnlyList<SwapRolloffLayer> rolloffs) =>
        CardRolloffs.Narrow(s, roundId, tied, rolloffs.Where(r => r.End == end).Select(r => r.Layer), lowestDecides: end == SwapEnd.High);
}
