namespace RollForBrew.Domain.RoomView;

public sealed record PlayerInfo(string Id, string? DisplayName, string? Email, string? AvatarUrl, bool IsTest);

public sealed record MenuRow(string PlayerId, string DrinkType, string? Milk, string? Sugar, bool Decaf, bool NoPreferenceSet);

public sealed record RateableRoundRow(Guid RoundId, string? BrewerDisplayName, string? BrewerEmail, DateTimeOffset ResolvedAt, int? MyScore);

public sealed record PendingSpellDrawRow(Guid RoundId, string Trigger, int OtherCount);

public sealed record ViewExtras(
    IReadOnlyList<PlayerInfo> Players,
    string? MyOrderForRound,
    string? MyMostRecentOrder,
    IReadOnlyList<MenuRow> Menu,
    RateableRoundRow? Rateable,
    string? RollInputMode,
    bool ViewerIsAdmin = false,
    PendingSpellDrawRow? MyPendingSpellDraw = null);
