using System.Text.Json;

namespace RollForBrew.Domain.Snapshot;


public sealed record RoomRow(Guid Id, bool IsTest, long Version = 0);

public sealed record RoundRow(
    Guid Id, Guid RoomId, string StartedBy, string Status, DateTimeOffset StartedAt,
    DateTimeOffset? ResolvedAt, DateTimeOffset? ClosedAt, string? BrewerId, int? CupsMade,
    int CurrentLayer, int BrewerModifierGain, int ReplayGeneration,
    IReadOnlyList<string> ReplayFrozenRollers, string? BrewerSource, Guid? BrewerSourceCastId,
    JsonElement? ScrappedGenerations);

public sealed record RoundParticipantRow(Guid RoundId, string PlayerId, DateTimeOffset DeclaredAt, DateTimeOffset? ExcludedAt);

public sealed record RoundLayerParticipantRow(Guid RoundId, int Layer, string PlayerId, DateTimeOffset EnteredAt, DateTimeOffset? ExcludedAt);

public sealed record RollRow(
    Guid RoundId, string PlayerId, int Layer, int Value, string InputMode, int ModifierSnapshot,
    DateTimeOffset RolledAt, int? DiscardedValue, bool EnteredByAdmin, int Generation);

public sealed record SpellCastRow(
    Guid Id, Guid RoundId, string CasterId, Guid CardInstanceId, string? TargetPlayerId, bool TargetPending,
    string? EffectKind, JsonElement? EffectParams, Guid? ParentCastId, DateTimeOffset CastAt,
    Guid? ReactionWindowId, bool Negated, long Seq, string? TargetRole, JsonElement? CastInputs,
    Guid? RedirectedToCastId, Guid? SeizedByCastId, Guid? CopiedCastId, int Generation, Guid? SourceCastId);

public sealed record ActiveEffectRow(
    Guid Id, Guid RoomId, string TargetPlayerId, string CasterId, Guid SourceCastId, Guid CardId,
    string EffectKind, JsonElement EffectParams, int? RoundsRemaining, DateTimeOffset CreatedAt,
    bool IsUndispellable, Guid? EndedInRoundId);

/// <summary><paramref name="IsTestCopy"/>: a Test Room copy (#644), which goes to test_spent rather than the deck.</summary>
public sealed record DeckInstanceRow(Guid Id, Guid CardId, string Location, string? HeldByPlayer, bool IsTestCopy = false);

public sealed record SpellCardRow(
    Guid Id, string Name, string CastingTime, string Target, string Tier, string EffectText,
    int? DurationRounds, string? Polarity, string? Edition = null);

public sealed record SpellCardEffectRow(Guid Id, Guid CardId, string TargetRole, string EffectKind, JsonElement EffectParams, int Ordinal);

public sealed record RoomPlayerRow(Guid RoomId, string PlayerId, int Modifier);

public sealed record ModifierAdjustmentRow(Guid Id, Guid RoomId, string TargetPlayerId, string ActorPlayerId, int Delta, string Reason, DateTimeOffset CreatedAt);

/// <summary>A Reaction Window. The trailing columns default for fixtures that predate them (#558).</summary>
public sealed record ReactionWindowRow(
    Guid Id, Guid RoundId, int Layer, string Status, int PollRound = 1,
    DateTimeOffset OpenedAt = default, DateTimeOffset PollRoundStartedAt = default, DateTimeOffset? ClosedAt = null);

/// <summary>A pass (own, or an auto-pass by vote or timeout) in one poll round of a window (#558).</summary>
public sealed record ReactionPassRow(Guid WindowId, int PollRound, string PlayerId, string Reason = "pass");

/// <summary>A Skip vote in one poll round of a window (#558).</summary>
public sealed record ReactionSkipVoteRow(Guid WindowId, int PollRound, string PlayerId);

/// <summary>A Round Replay decision the caster still owes (0090). The stall clock auto-declines it
/// after 5 minutes (#561).</summary>
public sealed record PendingRoundReplayRow(Guid RoundId, Guid RoomId, string CasterId, DateTimeOffset CreatedAt);

/// <summary>A player's earned-but-undrawn crit card slot for a round (<c>pending_spell_draws</c>).</summary>
public sealed record PendingSpellDrawRow(Guid RoundId, string PlayerId, string Trigger, DateTimeOffset CreatedAt = default);
