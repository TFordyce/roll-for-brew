using RollForBrew.Domain.Protocols;

namespace RollForBrew.Domain.RoomView;


public sealed record RoomViewResponse(long Version, RoomPart Room, ViewerPart Viewer);


public sealed record RoomPart(
    Guid RoomId,
    bool IsTest,
    IReadOnlyList<RosterEntry> Roster,
    ActiveRoundView? ActiveRound,
    IReadOnlyList<HistoryEntry> History,
    DateTimeOffset? NextStallDeadline,
    DateTimeOffset DbNow,
    IReadOnlyDictionary<string, string> NamesByPlayerId);

public sealed record RosterEntry(
    string PlayerId, string? DisplayName, string? Email, string? AvatarUrl, int Modifier, bool IsTest,
    IReadOnlyList<EffectBadge> EffectBadges, bool Joined);

public sealed record EffectBadge(Guid EffectId, string CardName, string Tier, string Polarity, int? RoundsRemaining);

public sealed record ParticipantView(
    string PlayerId, string? DisplayName, string? Email, string? AvatarUrl, int Modifier,
    DateTimeOffset DeclaredAt, DateTimeOffset? ExcludedAt, bool HasRolled);

public sealed record TiedParticipantView(
    string PlayerId, string? DisplayName, string? Email, string? AvatarUrl, int Modifier, DateTimeOffset? ExcludedAt, bool HasRolled);

/// <summary>Set while the current Layer is a Swap Roll-off (#707).</summary>
public sealed record SwapRolloffView(SwapEnd End, string CardName);

/// <summary>Set while the current Layer is a Tea-Maker Roll-off (#709).</summary>
public sealed record TeaMakerRolloffView(OverridePick Pick, string CardName);

public sealed record ActiveRoundView(
    Guid RoundId, string StartedBy, string Status, DateTimeOffset StartedAt, DateTimeOffset? ClosedAt,
    int CurrentLayer, bool IsTiePhase,
    IReadOnlyList<ParticipantView> Participants,
    IReadOnlyList<TiedParticipantView> TiedParticipants,
    IReadOnlyList<string> RolledPlayerIds,
    IReadOnlyList<string> ExpectedRollerIds,
    SwapRolloffView? SwapRolloff = null,
    TeaMakerRolloffView? TeaMakerRolloff = null);

public sealed record HistoryEntry(
    Guid RoundId, DateTimeOffset? ResolvedAt, int? CupsMade, string? BrewerId, string? BrewerName);


public sealed record ViewerPart(
    string PlayerId,
    bool HasDeclared,
    bool IsStarter,
    bool CanDeclare,
    bool CanWithdraw,
    bool CanClose,
    int NeedMoreToClose,
    bool CanDeclareLate,
    bool CanStartRound,
    bool IsTied,
    int? OwnRoll,
    int? LayerZeroOwnRoll,
    int? LayerZeroOwnDiscardedRoll,
    bool IsExpectedToRoll,
    bool IsPlayersTurnToRoll,
    bool NeedsRollInput,
    string? RollInputMode,
    Guid? OrderRoundId,
    string? MyOrderForRound,
    string? MyMostRecentOrder,
    string? DefaultDrinkType,
    bool OrderCue,
    IReadOnlyList<MenuEntryView> Menu,
    IReadOnlyList<ParticipantView> MenuParticipants,
    RateableRoundView? RateableRound,
    IReadOnlyList<HeldCard> HeldCards,
    HeldCard? HeldCard,
    HeldCard? HeldReactionCard,
    PendingSpellDrawView? PendingSpellDraw,
    IReadOnlyList<PendingCastRow> PendingCasts,
    IReadOnlyList<PendingDieRow> PendingSpellDice,
    string? SpellDieRollInputMode,
    CompelledCastView? CompelledCast,
    string? TeaPartyRevoltPickerId,
    IReadOnlyList<DispellableRow> DispellableEffects,
    IReadOnlyList<string> HeistTargetIds,
    LastDripPreviewRow? LastDripPreview,
    ReactionView? Reaction,
    PendingReplayView? PendingRoundReplay,
    Panels Panels);

public sealed record HeldCard(Guid InstanceId, string Location, string CardName, string CastingTime, string Target,
    string Tier, string EffectText, string? EffectKind, string Edition);

public sealed record PendingCastRow(Guid CastId, string CardName, string Target);

public sealed record PendingDieRow(Guid CastId, string CardName, string Dice);

public sealed record CompelledCastRow(string CastingTime, string CardName, string BrewmageddonCasterId);

public sealed record DispellableRow(Guid EffectId, string TargetPlayerId, string TargetDisplayName, string CardName, string Tier);

public sealed record PassedOverRow(string PlayerId, string Reason);

public sealed record LastDripPreviewRow(string? TargetPlayerId, string? Reason, IReadOnlyList<PassedOverRow>? PassedOver);

public sealed record ReactionStackRow(Guid CastId, string CardName, string CasterId, string CasterName, string TargetStamp,
    bool Negated, Guid? ParentCastId, long Seq);

public sealed record PendingPlayerRow(string PlayerId, string DisplayName);

public sealed record SkipVoteRow(DateTimeOffset PollRoundStartedAt, int Votes, int Threshold, bool HasVoted, bool CanVote, bool WaitedOn);

public sealed record CourageTokenRow(Guid EffectId, string GiverPlayerId, string GiverDisplayName, string Dice);

public sealed record MenuEntryView(string PlayerId, string DrinkType, string? Milk, string? Sugar, bool Decaf, bool NoPreferenceSet);

public sealed record RateableRoundView(Guid RoundId, string? BrewerDisplayName, string? BrewerEmail, DateTimeOffset ResolvedAt, int? MyScore);

public sealed record PendingSpellDrawView(Guid RoundId, string Trigger, int OtherCount, IReadOnlyList<string> CatalogNames);

public sealed record CompelledCastView(
    CompelledCastRow? Mine,
    Guid RoundId,
    IReadOnlyList<string> WaitingOnOthers,
    DateTimeOffset? StepEndedAt);

public sealed record ReactionView(
    Guid WindowId, int Layer, int PollRound, bool Eligible, bool AlreadyPassed,
    IReadOnlyList<ReactionStackRow> Stack,
    IReadOnlyList<PendingPlayerRow> PendingPlayers,
    SkipVoteRow? SkipVote,
    IReadOnlyList<CourageTokenRow> CourageTokens,
    bool Compelled,
    IReadOnlyList<ReactionStackRow> StackInResolutionOrder);

public sealed record PendingReplayView(Guid RoundId, string CasterId, string? CasterDisplayName, bool IsCaster, DateTimeOffset CreatedAt);

public sealed record Panels(
    bool BrewRating,
    bool Menu,
    bool SpellDrawChoice,
    bool RoundReplayPrompt,
    bool PendingSpellDie,
    bool CompelledCast,
    bool TeaPartyRevolt,
    bool SpellCards,
    bool TieBanner,
    bool RoundReveal,
    bool LateDeclare,
    bool WhosIn,
    bool RollInput,
    bool ReactionBanner,
    bool IdleRoom);
