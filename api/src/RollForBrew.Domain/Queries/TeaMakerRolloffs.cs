using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Queries;

/// <summary>Reads the Tea-Maker Roll-offs (#709, see GLOSSARY.md) marked on a round's casts. A copied
/// card's are marked on the cast that copied it.</summary>
public static class TeaMakerRolloffs
{
    /// <summary>The <c>cast_inputs</c> key, reused as the Trace step's extra.</summary>
    public const string InputsKey = "tea_maker_rolloffs";

    /// <summary>First to last, for every card.</summary>
    public static IReadOnlyList<TeaMakerRolloffLayer> Of(RoundSnapshot s, Guid roundId) =>
        [.. Marked(s, roundId).Select(m => m.Rolloff).DistinctBy(r => r.Layer).OrderBy(r => r.Layer)];

    /// <summary>First to last, for one card.</summary>
    public static IReadOnlyList<TeaMakerRolloffLayer> Of(RoundSnapshot s, Guid roundId, Guid cardInstanceId, string casterId) =>
        [.. Marked(s, roundId).Where(m => m.Cast.CardInstanceId == cardInstanceId && m.Cast.CasterId == casterId)
            .Select(m => m.Rolloff).DistinctBy(r => r.Layer).OrderBy(r => r.Layer)];

    public static TeaMakerRolloffLayer? At(RoundSnapshot s, Guid roundId, int layer) =>
        Of(s, roundId).FirstOrDefault(r => r.Layer == layer);

    /// <summary>The cast whose card is rolling off on <paramref name="layer"/>.</summary>
    public static SpellCastRow? CastAt(RoundSnapshot s, Guid roundId, int layer) =>
        Marked(s, roundId).FirstOrDefault(m => m.Rolloff.Layer == layer).Cast;

    private static IEnumerable<(SpellCastRow Cast, TeaMakerRolloffLayer Rolloff)> Marked(RoundSnapshot s, Guid roundId) =>
        s.SpellCasts.Where(c => c.RoundId == roundId && c.CastInputs.Has(InputsKey)).OrderBy(c => c.Seq)
            .SelectMany(c => (c.CastInputs.Read<TeaMakerRolloffLayer[]>(InputsKey) ?? []).Select(r => (c, r)));
}
