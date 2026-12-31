using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Queries;

/// <summary>Reads the Tea-Maker Roll-offs (#709, see GLOSSARY.md) marked on a round's winning
/// <c>tea_maker_override</c> cast, or on the cast that copied it.</summary>
public static class TeaMakerRolloffs
{
    /// <summary>The <c>cast_inputs</c> key, reused as the Trace step's extra.</summary>
    public const string InputsKey = "tea_maker_rolloffs";

    /// <summary>First to last.</summary>
    public static IReadOnlyList<TeaMakerRolloffLayer> Of(RoundSnapshot s, Guid roundId) =>
        [.. Cast(s, roundId)?.CastInputs.Read<TeaMakerRolloffLayer[]>(InputsKey)?.OrderBy(r => r.Layer) ?? Enumerable.Empty<TeaMakerRolloffLayer>()];

    public static TeaMakerRolloffLayer? At(RoundSnapshot s, Guid roundId, int layer) =>
        Of(s, roundId).FirstOrDefault(r => r.Layer == layer);

    public static SpellCastRow? Cast(RoundSnapshot s, Guid roundId) => CardRolloffs.MarkedCast(s, roundId, InputsKey);

    /// <summary>The lowest roll makes tea.</summary>
    public static IReadOnlyList<string> Contenders(RoundSnapshot s, Guid roundId, IReadOnlyList<string> tied) =>
        CardRolloffs.Narrow(s, roundId, tied, Of(s, roundId).Select(r => r.Layer), lowestDecides: true);
}
