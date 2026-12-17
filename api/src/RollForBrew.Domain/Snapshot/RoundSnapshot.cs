using System.Text.Json;
using System.Text.Json.Serialization;

namespace RollForBrew.Domain.Snapshot;

public sealed record RoundSnapshot(
    Guid RoomId,
    DateTimeOffset DbNow,
    IReadOnlyList<RoomRow> Rooms,
    IReadOnlyList<RoundRow> Rounds,
    IReadOnlyList<RoundParticipantRow> RoundParticipants,
    IReadOnlyList<RoundLayerParticipantRow> RoundLayerParticipants,
    IReadOnlyList<RollRow> Rolls,
    IReadOnlyList<SpellCastRow> SpellCasts,
    IReadOnlyList<ActiveEffectRow> ActiveEffects,
    IReadOnlyList<DeckInstanceRow> DeckInstances,
    IReadOnlyList<SpellCardRow> SpellCards,
    IReadOnlyList<SpellCardEffectRow> SpellCardEffects,
    IReadOnlyList<RoomPlayerRow> RoomPlayers,
    IReadOnlyList<ModifierAdjustmentRow> ModifierAdjustments,
    IReadOnlyList<ReactionWindowRow>? ReactionWindows = null,
    IReadOnlyList<ReactionPassRow>? ReactionPasses = null,
    IReadOnlyList<ReactionSkipVoteRow>? ReactionSkipVotes = null,
    IReadOnlyList<PendingRoundReplayRow>? PendingRoundReplays = null,
    IReadOnlyList<Guid>? InDeckCardIds = null,
    IReadOnlyList<PendingSpellDrawRow>? PendingSpellDraws = null)
{
    /// <summary>The cards with an instance in the deck, which Genie in the Teapot may name (#672); absent from older fixtures.</summary>
    [JsonIgnore]
    public IReadOnlyList<Guid> InDeck => InDeckCardIds ?? [];

    /// <summary>The golden fixtures predate this table, so it may be absent.</summary>
    [JsonIgnore]
    public IReadOnlyList<ReactionWindowRow> Windows => ReactionWindows ?? [];

    /// <summary>Passes on the room's windows (#558); absent from older fixtures.</summary>
    [JsonIgnore]
    public IReadOnlyList<ReactionPassRow> Passes => ReactionPasses ?? [];

    /// <summary>Skip votes on the room's windows (#558); absent from older fixtures.</summary>
    [JsonIgnore]
    public IReadOnlyList<ReactionSkipVoteRow> SkipVotes => ReactionSkipVotes ?? [];

    /// <summary>The room's pending Round Replay decisions (#561); absent from older fixtures.</summary>
    [JsonIgnore]
    public IReadOnlyList<PendingRoundReplayRow> PendingReplays => PendingRoundReplays ?? [];

    /// <summary>The room's pending Spell Draws for its rounds; absent from older fixtures.</summary>
    [JsonIgnore]
    public IReadOnlyList<PendingSpellDrawRow> PendingDraws => PendingSpellDraws ?? [];

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    public static RoundSnapshot Parse(string json) =>
        JsonSerializer.Deserialize<RoundSnapshot>(json, Json) ?? throw new InvalidDataException("empty snapshot");

    public static RoundSnapshot Parse(JsonElement json) =>
        json.Deserialize<RoundSnapshot>(Json) ?? throw new InvalidDataException("empty snapshot");
}
