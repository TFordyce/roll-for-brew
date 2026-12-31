using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

public sealed record Resolution(
    string Outcome,
    int Layer,
    string? BrewerId,
    string? BrewerSource,
    IReadOnlyList<string>? TiedPlayerIds,
    int CupsMade,
    int? ModifierGain,
    bool NoModifierGain,
    EarlTransfer? EarlTransfer,
    BrewerRecord? BrewerRecord,
    IReadOnlyList<TraceStep> Trace,
    IReadOnlyList<SummaryEntry>? Players,
    DerivedCastState Derived,
    PendingTeaMakerRolloff? PendingRolloff = null,
    PendingRevoltPick? PendingPick = null);

/// <summary>An override whose pick is tied: nothing resolves until <c>TiedPlayerIds</c> have rolled off.
/// The cast's card and caster find its stored row, or its copier's when the cast is a copy.</summary>
public sealed record PendingTeaMakerRolloff(Guid CardInstanceId, string CasterId, IReadOnlyList<TeaMakerRolloffLayer> Layers);

/// <summary>The dice are final, and <paramref name="PickerId"/> has to choose who makes tea (Tea Party Revolt).</summary>
public sealed record PendingRevoltPick(Guid CardInstanceId, string CasterId, string PickerId);

public sealed record EarlTransfer(Guid ActiveEffectId, string FromPlayerId, string ToPlayerId, Guid CastId);

public sealed record BrewerRecord(string Source, Guid CastId);

public sealed record SummaryEntry(
    string PlayerId, int Roll, decimal Snapshot, decimal Composed, decimal Total, string? Nat, bool DiceReduced);

public sealed record HeistMove(Guid CastId, Guid InstanceId, string Location, string ThiefPlayerId, string VictimPlayerId);

public sealed record DerivedCastState(
    IReadOnlyList<CastFlags> CastFlags,
    IReadOnlyList<SpellCastRow> SynthesizedCasts,
    IReadOnlyDictionary<string, int> RoomPlayerModifiers,
    Guid RoomId,
    Guid RoundId,
    DateTimeOffset DbNow,
    IReadOnlyList<HeistMove> HeistMoves,
    string? PendingReplayCaster = null,
    IReadOnlyList<Guid>? SupersededEarlEffectIds = null)
{
    public static readonly DerivedCastState Empty = new([], [], new Dictionary<string, int>(), Guid.Empty, Guid.Empty, DateTimeOffset.MinValue, []);
}

public sealed record CastFlags(
    Guid CastId, bool Negated, Guid? RedirectedToCastId, Guid? SeizedByCastId, Guid? CopiedCastId,
    string? TargetPlayerId, string? TargetRole, bool TargetPending, bool SeizedKept = false);
