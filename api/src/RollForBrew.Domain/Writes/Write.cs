using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

/// <summary>Base type for every dumb, single-statement persistence write (ADR 0010, ADR 0012).</summary>
public abstract record Write;

// Round resolution and roll-shim writes.
public sealed record InsertSpellCast(SpellCastRow Row) : Write;
public sealed record UpdateCastFlags(CastFlags Flags) : Write;
public sealed record SetRoomPlayerModifier(Guid RoomId, string PlayerId, int Value) : Write;
public sealed record SetRoundTraceAndSummary(Guid RoundId, string TraceJson, string SummaryJson) : Write;
public sealed record SetRoundResolution(Guid RoundId, string? BrewerId, int CupsMade, int BrewerModifierGain, DateTimeOffset ResolvedAt) : Write;
public sealed record IncrementRoomPlayerModifier(Guid RoomId, string PlayerId, int Delta) : Write;
public sealed record MoveHeistCard(Guid CastId, Guid InstanceId, string Location, string ThiefPlayerId, string VictimPlayerId) : Write;
public sealed record TransferEarlTitle(Guid RoundId, Guid FromEffectId, Guid ToEffectId, string FromPlayerId, string ToPlayerId, Guid CastId) : Write;
public sealed record SetBrewerSource(Guid RoundId, string Source, Guid? CastId) : Write;
public sealed record RecordPendingReplay(Guid RoundId, Guid RoomId, string CasterId) : Write;
public sealed record AdvanceTieLayer(Guid RoundId, IReadOnlyList<string> TiedPlayerIds) : Write;
public sealed record EndEarlTitles(Guid RoundId, IReadOnlyList<Guid> EffectIds) : Write;
/// <summary>A roll made again because a card that changed how it was rolled turned out to apply differently.</summary>
public sealed record ReplaceRoll(Guid RoundId, string PlayerId, int Value, int? DiscardedValue) : Write;
/// <summary>A lasting effect moves to another player, because its card was turned back.</summary>
public sealed record RetargetActiveEffect(Guid EffectId, string TargetPlayerId) : Write;
public sealed record SetRollValue(Guid RoundId, int Layer, string PlayerId, int Value) : Write;
public sealed record SetCastRollTransform(Guid CastId, string RollTransformJson) : Write;
